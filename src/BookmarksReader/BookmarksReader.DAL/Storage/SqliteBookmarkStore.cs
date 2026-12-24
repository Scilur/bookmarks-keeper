using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using BookmarksReader.DAL.Bookmarks;
using Microsoft.Data.Sqlite;

namespace BookmarksReader.DAL.Storage;

/// <summary>
/// Bookmark storage in SQLite: flat <c>folders</c> and <c>bookmarks</c> tables that can rebuild
/// the original JSON without losing data.
/// </summary>
/// <remarks>
/// <para>
/// Every node is stored in two layers: typed columns (for queries and indexes) and
/// <c>props_json</c>, an exact copy of all node properties except <c>children</c>, kept in the
/// original order and with the original value literals. It is <c>props_json</c> that is used for
/// the rebuild, so fields missing from the typed schema (for example <c>guid</c> or
/// <c>meta_info</c>) are not lost.
/// </para>
/// <para>
/// The order of children is defined by the (parent, <c>position</c>) pair: the position is the index
/// in the original <c>children</c> array, so folders and bookmarks that live in the same folder are
/// sorted into one sequence and restored in the right order.
/// </para>
/// </remarks>
public sealed partial class SqliteBookmarkStore : IBookmarkStore
{
    /// <summary>Schema version; written to <c>PRAGMA user_version</c>.</summary>
    public const int SchemaVersion = 11;

    private const string ChildrenPropertyName = "children";
    private const string RootsPropertyName = "roots";

    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS documents (
            id                 INTEGER PRIMARY KEY AUTOINCREMENT,
            code               TEXT,
            source_path        TEXT,
            source_name        TEXT,
            length_bytes       INTEGER,
            sha256             TEXT,
            root_kind          TEXT    NOT NULL,
            root_props_json    TEXT,
            roots_ordinal      INTEGER,
            imported_at        TEXT    NOT NULL,
            meta_json          TEXT,
            node_count         INTEGER NOT NULL DEFAULT 0,
            folder_count       INTEGER NOT NULL DEFAULT 0,
            bookmark_count     INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS folders (
            id                  INTEGER PRIMARY KEY AUTOINCREMENT,
            document_id         INTEGER NOT NULL REFERENCES documents (id) ON DELETE CASCADE,
            parent_id           INTEGER          REFERENCES folders (id) ON DELETE CASCADE,
            position            INTEGER NOT NULL,
            depth               INTEGER NOT NULL,
            root_key            TEXT,
            chrome_id           TEXT,
            parent_chrome_id    TEXT,
            title               TEXT,
            date_added          INTEGER,
            date_group_modified INTEGER,
            syncing             INTEGER,
            folder_type         TEXT,
            index_value         INTEGER,
            children_ordinal    INTEGER NOT NULL,
            props_json          TEXT    NOT NULL,
            raw_json            TEXT
        );

        CREATE TABLE IF NOT EXISTS descriptions (
            id           INTEGER PRIMARY KEY AUTOINCREMENT,
            url          TEXT    NOT NULL,
            video_id              TEXT,
            parent_description_id INTEGER REFERENCES descriptions (id) ON DELETE CASCADE,
            position              INTEGER NOT NULL DEFAULT 0,
            status                TEXT    NOT NULL,
            result_json           TEXT,
            is_success            INTEGER,
            errors_json           TEXT,
            created_at            TEXT    NOT NULL,
            processed_at          TEXT
        );

        CREATE TABLE IF NOT EXISTS transcripts (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            video_id          TEXT    NOT NULL UNIQUE,
            url               TEXT    NOT NULL,
            language          TEXT,
            is_auto_generated INTEGER,
            text              TEXT    NOT NULL,
            segments_json     TEXT,
            captured_at       TEXT    NOT NULL,
            received_at       TEXT    NOT NULL,
            status            TEXT    NOT NULL DEFAULT 'Collected'
        );

        CREATE TABLE IF NOT EXISTS job_runs (
            id                INTEGER PRIMARY KEY AUTOINCREMENT,
            job_type          TEXT    NOT NULL,
            mode              TEXT,
            document_id       INTEGER,
            document_code     TEXT,
            status            TEXT    NOT NULL,
            started_at        TEXT    NOT NULL,
            finished_at       TEXT,
            processed_count   INTEGER NOT NULL DEFAULT 0,
            failed_count      INTEGER NOT NULL DEFAULT 0,
            unsupported_count INTEGER NOT NULL DEFAULT 0,
            created_count     INTEGER NOT NULL DEFAULT 0,
            reused_count      INTEGER NOT NULL DEFAULT 0,
            error             TEXT
        );

        CREATE INDEX IF NOT EXISTS ix_job_runs_started ON job_runs (started_at DESC);
        CREATE TABLE IF NOT EXISTS bookmarks (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            document_id      INTEGER NOT NULL REFERENCES documents (id) ON DELETE CASCADE,
            folder_id        INTEGER          REFERENCES folders (id) ON DELETE CASCADE,
            description_id   INTEGER          REFERENCES descriptions (id) ON DELETE SET NULL,
            position         INTEGER NOT NULL,
            root_key         TEXT,
            chrome_id        TEXT,
            parent_chrome_id TEXT,
            title            TEXT,
            url              TEXT,
            date_added       INTEGER,
            syncing          INTEGER,
            index_value      INTEGER,
            props_json       TEXT    NOT NULL,
            raw_json         TEXT
        );

        CREATE VIEW IF NOT EXISTS v_nodes AS
            SELECT document_id, id AS node_id, 'folder' AS kind, parent_id, position, depth,
                   chrome_id, parent_chrome_id, title, NULL AS url, date_added
            FROM folders
            UNION ALL
            SELECT document_id, id, 'bookmark', folder_id, position, NULL,
                   chrome_id, parent_chrome_id, title, url, date_added
            FROM bookmarks;
        """;

    /// <summary>
    /// Indexes are kept out of <see cref="SchemaSql"/> so that a bulk import can drop them,
    /// load the rows and rebuild them afterwards: maintaining nine B-trees per inserted row
    /// costs several times more than building them once at the end.
    /// </summary>
    private const string IndexSql = """
        CREATE INDEX IF NOT EXISTS ix_folders_parent   ON folders (document_id, parent_id, position);
        CREATE INDEX IF NOT EXISTS ix_folders_title    ON folders (title);
        CREATE INDEX IF NOT EXISTS ix_bookmarks_parent ON bookmarks (document_id, folder_id, position);
        CREATE INDEX IF NOT EXISTS ix_bookmarks_url    ON bookmarks (url);
        CREATE INDEX IF NOT EXISTS ix_bookmarks_title  ON bookmarks (title);

        CREATE INDEX IF NOT EXISTS ix_bookmarks_description ON bookmarks (description_id);
        CREATE INDEX IF NOT EXISTS ix_descriptions_status    ON descriptions (status, id);
        CREATE INDEX IF NOT EXISTS ix_descriptions_url       ON descriptions (url);
        CREATE INDEX IF NOT EXISTS ix_descriptions_video     ON descriptions (video_id);
        CREATE INDEX IF NOT EXISTS ix_descriptions_parent    ON descriptions (parent_description_id, position);
        CREATE INDEX IF NOT EXISTS ix_transcripts_url        ON transcripts (url);

        CREATE UNIQUE INDEX IF NOT EXISTS ux_documents_code ON documents (code);

        CREATE UNIQUE INDEX IF NOT EXISTS ux_folders_root_position
            ON folders (document_id, position) WHERE parent_id IS NULL;
        CREATE UNIQUE INDEX IF NOT EXISTS ux_folders_child_position
            ON folders (document_id, parent_id, position) WHERE parent_id IS NOT NULL;
        CREATE UNIQUE INDEX IF NOT EXISTS ux_bookmarks_root_position
            ON bookmarks (document_id, position) WHERE folder_id IS NULL;
        CREATE UNIQUE INDEX IF NOT EXISTS ux_bookmarks_child_position
            ON bookmarks (document_id, folder_id, position) WHERE folder_id IS NOT NULL;
        """;

    private const string DropIndexSql = """
        DROP INDEX IF EXISTS ix_folders_parent;
        DROP INDEX IF EXISTS ix_folders_title;
        DROP INDEX IF EXISTS ix_bookmarks_parent;
        DROP INDEX IF EXISTS ix_bookmarks_url;
        DROP INDEX IF EXISTS ix_bookmarks_title;
        DROP INDEX IF EXISTS ix_bookmarks_description;
        DROP INDEX IF EXISTS ix_descriptions_parent;
        DROP INDEX IF EXISTS ux_folders_root_position;
        DROP INDEX IF EXISTS ux_folders_child_position;
        DROP INDEX IF EXISTS ux_bookmarks_root_position;
        DROP INDEX IF EXISTS ux_bookmarks_child_position;
        """;

    private readonly string _connectionString;
    private readonly object _sync = new();
    private bool _initialized;

    public SqliteBookmarkStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true,
        }.ToString();
    }

    /// <summary>Full path to the database file.</summary>
    public string DatabasePath { get; }

    /// <summary>Creates the schema if it does not exist yet. Called automatically before an import.</summary>
    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        lock (_sync)
        {
            if (_initialized)
            {
                return;
            }

            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var connection = OpenConnection();

            using (var versionCommand = connection.CreateCommand())
            {
                versionCommand.CommandText = "PRAGMA user_version;";
                var current = Convert.ToInt32(versionCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (current > SchemaVersion)
                {
                    throw new InvalidOperationException(
                        $"The database was created by a newer schema version ({current} > {SchemaVersion}): {DatabasePath}");
                }
            }

            using (var walCommand = connection.CreateCommand())
            {
                walCommand.CommandText = "PRAGMA journal_mode=WAL;";
                walCommand.ExecuteScalar();
            }

            using (var schemaCommand = connection.CreateCommand())
            {
                schemaCommand.CommandText = SchemaSql;
                schemaCommand.ExecuteNonQuery();
            }

            // Databases created before schema version 2 have no "code" column yet.
            if (!HasColumn(connection, "documents", "code"))
            {
                Execute(connection, "ALTER TABLE documents ADD COLUMN code TEXT;");
            }

            // Databases created before schema version 8 keep no parsed video id for descriptions.
            if (!HasColumn(connection, "descriptions", "video_id"))
            {
                Execute(connection, "ALTER TABLE descriptions ADD COLUMN video_id TEXT;");
            }

            // Databases created before schema version 11 cannot store the videos of a playlist or channel.
            if (!HasColumn(connection, "descriptions", "parent_description_id"))
            {
                Execute(connection, "ALTER TABLE descriptions ADD COLUMN parent_description_id INTEGER REFERENCES descriptions (id) ON DELETE CASCADE;");
            }

            if (!HasColumn(connection, "descriptions", "position"))
            {
                Execute(connection, "ALTER TABLE descriptions ADD COLUMN position INTEGER NOT NULL DEFAULT 0;");
            }

            BackfillDescriptionVideoIds(connection, transaction: null);

            // Databases created before schema version 10 cannot tell a captured transcript from a
            // report that the video has none; the extension marks the latter with a text prefix.
            if (!HasColumn(connection, "transcripts", "status"))
            {
                Execute(connection, "ALTER TABLE transcripts ADD COLUMN status TEXT NOT NULL DEFAULT 'Collected';");
                Execute(connection, $"UPDATE transcripts SET status = '{TranscriptStatus.Unavailable}' WHERE text LIKE '{TranscriptStatus.ErrorPrefix}%';");
            }

            // Databases created before schema version 9 may keep collected descriptions without
            // the moment they were collected; the export needs that value to resolve conflicts.
            BackfillDescriptionTimestamps(connection);

            // Databases created before schema version 7 keep no metadata of the imported file.
            if (!HasColumn(connection, "documents", "meta_json"))
            {
                Execute(connection, "ALTER TABLE documents ADD COLUMN meta_json TEXT;");
            }

            // Databases created before schema version 6 have no job mode yet.
            if (!HasColumn(connection, "job_runs", "mode"))
            {
                Execute(connection, "ALTER TABLE job_runs ADD COLUMN mode TEXT;");
            }

            // Databases created before schema version 3 have no description link yet.
            if (!HasColumn(connection, "bookmarks", "description_id"))
            {
                Execute(connection, "ALTER TABLE bookmarks ADD COLUMN description_id INTEGER REFERENCES descriptions (id) ON DELETE SET NULL;");
            }

            using (var indexCommand = connection.CreateCommand())
            {
                indexCommand.CommandText = IndexSql;
                indexCommand.ExecuteNonQuery();
            }

            using (var versionCommand = connection.CreateCommand())
            {
                versionCommand.CommandText = $"PRAGMA user_version={SchemaVersion};";
                versionCommand.ExecuteNonQuery();
            }

            _initialized = true;
        }
    }

    /// <summary>
    /// Gives a collection time to descriptions that hold a result but were stored without one.
    /// The current moment is the only defensible value: the real collection time is not recoverable.
    /// </summary>
    private static int BackfillDescriptionTimestamps(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE descriptions
            SET processed_at = $now
            WHERE processed_at IS NULL
              AND (status = $processed OR is_success IS NOT NULL OR result_json IS NOT NULL);
            """;
        command.Parameters.AddWithValue("$now", FormatTimestamp(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Fills <c>descriptions.video_id</c> for rows that were written before the column existed.
    /// A link that is not a YouTube video is stored as an empty string, so it is not parsed again.
    /// </summary>
    private static int BackfillDescriptionVideoIds(SqliteConnection connection, SqliteTransaction? transaction)
    {
        var pending = new List<(long Id, string Url)>();

        using (var selectCommand = connection.CreateCommand())
        {
            selectCommand.Transaction = transaction;
            selectCommand.CommandText = "SELECT id, url FROM descriptions WHERE video_id IS NULL;";

            using var reader = selectCommand.ExecuteReader();

            while (reader.Read())
            {
                pending.Add((reader.GetInt64(0), reader.GetString(1)));
            }
        }

        if (pending.Count == 0)
        {
            return 0;
        }

        using var ownTransaction = transaction is null ? connection.BeginTransaction() : null;
        var activeTransaction = transaction ?? ownTransaction!;

        using var updateCommand = connection.CreateCommand();
        updateCommand.Transaction = activeTransaction;
        updateCommand.CommandText = "UPDATE descriptions SET video_id = $video WHERE id = $id;";
        updateCommand.Parameters.Add("$video", SqliteType.Text);
        updateCommand.Parameters.Add("$id", SqliteType.Integer);

        foreach (var (id, url) in pending)
        {
            updateCommand.Parameters["$video"].Value = YoutubeUrlParser.TryGetVideoId(url, out var videoId)
                ? videoId
                : string.Empty;
            updateCommand.Parameters["$id"].Value = id;
            updateCommand.ExecuteNonQuery();
        }

        ownTransaction?.Commit();
        return pending.Count;
    }

    /// <summary>
    /// Imports the whole parsed model in a single transaction and returns the document identifier.
    /// </summary>
    /// <param name="data">
    /// The parsed data. Source metadata (path, name, size, SHA-256) is taken from
    /// <see cref="BookmarksData.Source"/>: the store never touches the file itself.
    /// </param>
    /// <param name="code">Unique code the import is stored under.</param>
    /// <exception cref="DuplicateImportCodeException">An import with this code already exists.</exception>
    public long Import(BookmarksData data, string code)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        Initialize();

        var source = data.Source;
        var rootKind = DescribeRoot(data.Root, out var rootPropsJson, out var rootsOrdinal);

        using var connection = OpenConnection();

        if (FindDocumentIdByCode(connection, code) is { } existingDocumentId)
        {
            throw new DuplicateImportCodeException(code, existingDocumentId);
        }

        // A fresh database is loaded with the indexes dropped and rebuilt once at the end:
        // maintaining nine B-trees per inserted row costs several times more than one bulk build.
        var bulkLoad = IsEmpty(connection);
        if (bulkLoad)
        {
            Execute(connection, DropIndexSql);
        }

        try
        {
            return ImportCore(connection, data, code, source, rootKind, rootPropsJson, rootsOrdinal);
        }
        finally
        {
            if (bulkLoad)
            {
                Execute(connection, IndexSql);
            }
        }
    }

    private static long ImportCore(
        SqliteConnection connection,
        BookmarksData data,
        string code,
        BookmarksSource? source,
        string rootKind,
        string? rootPropsJson,
        int? rootsOrdinal)
    {
        using var transaction = connection.BeginTransaction();

        var documentId = InsertDocumentRow(
            connection,
            transaction,
            code,
            source?.Path,
            source?.Name,
            source?.LengthBytes,
            source?.Sha256,
            rootKind,
            rootPropsJson,
            rootsOrdinal,
            data.Metadata?.Json);

        using var folderCommand = CreateFolderInsertCommand(connection, transaction);
        using var bookmarkCommand = CreateBookmarkInsertCommand(connection, transaction);

        var nextFolderId = GetNextId(connection, transaction, "folders");
        var nextBookmarkId = GetNextId(connection, transaction, "bookmarks");

        var folderCount = 0;
        var bookmarkCount = 0;

        var stack = new Stack<PendingNode>();
        for (var i = data.Roots.Count - 1; i >= 0; i--)
        {
            stack.Push(new PendingNode(data.Roots[i], ParentRowId: null, Position: i, Depth: 0));
        }

        while (stack.Count > 0)
        {
            var pending = stack.Pop();
            var item = pending.Item;
            var propsJson = BuildObjectJson(
                item.Json,
                item.IsFolder ? ChildrenPropertyName : null,
                out var childrenOrdinal);
            var rawJson = item.Json.ValueKind == JsonValueKind.Object ? null : item.Json.GetRawText();

            long rowId;
            if (item.IsFolder)
            {
                rowId = nextFolderId++;
                InsertFolder(folderCommand, rowId, documentId, pending, item, propsJson, childrenOrdinal, rawJson);
                folderCount++;
            }
            else
            {
                rowId = nextBookmarkId++;
                InsertBookmark(bookmarkCommand, rowId, documentId, pending, item, propsJson, rawJson);
                bookmarkCount++;
            }

            var childCount = item.ChildCount;
            for (var i = childCount - 1; i >= 0; i--)
            {
                stack.Push(new PendingNode(item.Children[i], rowId, Position: i, Depth: pending.Depth + 1));
            }
        }

        using (var updateCommand = connection.CreateCommand())
        {
            updateCommand.Transaction = transaction;
            updateCommand.CommandText = """
                UPDATE documents
                SET node_count = $nodes, folder_count = $folders, bookmark_count = $bookmarks
                WHERE id = $id;
                """;
            updateCommand.Parameters.AddWithValue("$nodes", folderCount + bookmarkCount);
            updateCommand.Parameters.AddWithValue("$folders", folderCount);
            updateCommand.Parameters.AddWithValue("$bookmarks", bookmarkCount);
            updateCommand.Parameters.AddWithValue("$id", documentId);
            updateCommand.ExecuteNonQuery();
        }

        ImportDescriptions(connection, transaction, data.Descriptions, documentId);

        transaction.Commit();
        return documentId;
    }

    /// <summary>
    /// Stores the descriptions that came with the imported file. A description already known for the
    /// same URL is replaced only when the imported copy was processed later.
    /// </summary>
    private static void ImportDescriptions(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ImportedDescription> descriptions,
        long documentId)
    {
        if (descriptions.Count == 0)
        {
            return;
        }

        using var findCommand = connection.CreateCommand();
        findCommand.Transaction = transaction;
        findCommand.CommandText = """
            SELECT id, processed_at
            FROM descriptions
            WHERE url = $url
            ORDER BY id
            LIMIT 1;
            """;
        var urlParameter = findCommand.Parameters.Add("$url", SqliteType.Text);

        using var insertCommand = connection.CreateCommand();
        insertCommand.Transaction = transaction;
        insertCommand.CommandText = """
            INSERT INTO descriptions (url, video_id, status, result_json, is_success, errors_json, created_at, processed_at)
            VALUES ($url, $video, $status, $result, $success, $errors, $created, $processed);
            """;
        insertCommand.Parameters.Add("$url", SqliteType.Text);
        insertCommand.Parameters.Add("$video", SqliteType.Text);
        insertCommand.Parameters.Add("$status", SqliteType.Text);
        insertCommand.Parameters.Add("$result", SqliteType.Text);
        insertCommand.Parameters.Add("$success", SqliteType.Integer);
        insertCommand.Parameters.Add("$errors", SqliteType.Text);
        insertCommand.Parameters.Add("$created", SqliteType.Text);
        insertCommand.Parameters.Add("$processed", SqliteType.Text);

        using var updateCommand = connection.CreateCommand();
        updateCommand.Transaction = transaction;
        updateCommand.CommandText = """
            UPDATE descriptions
            SET status = $status,
                result_json = $result,
                is_success = $success,
                errors_json = $errors,
                processed_at = $processed
            WHERE id = $id;
            """;
        updateCommand.Parameters.Add("$status", SqliteType.Text);
        updateCommand.Parameters.Add("$result", SqliteType.Text);
        updateCommand.Parameters.Add("$success", SqliteType.Integer);
        updateCommand.Parameters.Add("$errors", SqliteType.Text);
        updateCommand.Parameters.Add("$processed", SqliteType.Text);
        updateCommand.Parameters.Add("$id", SqliteType.Integer);

        foreach (var description in descriptions)
        {
            urlParameter.Value = description.Url;

            long? existingId = null;
            DateTimeOffset? existingProcessedAt = null;

            using (var reader = findCommand.ExecuteReader())
            {
                if (reader.Read())
                {
                    existingId = reader.GetInt64(0);
                    existingProcessedAt = reader.IsDBNull(1) ? null : ParseTimestamp(reader.GetString(1));
                }
            }

            var videoId = YoutubeUrlParser.TryGetVideoId(description.Url, out var parsedVideoId)
                ? parsedVideoId
                : string.Empty;

            if (existingId is null)
            {
                insertCommand.Parameters["$url"].Value = description.Url;
                insertCommand.Parameters["$video"].Value = videoId;
                insertCommand.Parameters["$status"].Value = description.Status;
                insertCommand.Parameters["$result"].Value = (object?)description.ResultJson ?? DBNull.Value;
                insertCommand.Parameters["$success"].Value = description.IsSuccess is { } success
                    ? (success ? 1 : 0)
                    : DBNull.Value;
                insertCommand.Parameters["$errors"].Value = (object?)description.ErrorsJson ?? DBNull.Value;
                insertCommand.Parameters["$created"].Value = FormatTimestamp(description.CreatedAt ?? DateTimeOffset.UtcNow);
                insertCommand.Parameters["$processed"].Value = description.ProcessedAt is { } processed
                    ? FormatTimestamp(processed)
                    : DBNull.Value;
                insertCommand.ExecuteNonQuery();
                continue;
            }

            // The later copy wins; without a timestamp the stored row is kept.
            if (description.ProcessedAt is not { } importedProcessedAt ||
                (existingProcessedAt is { } current && importedProcessedAt <= current))
            {
                continue;
            }

            updateCommand.Parameters["$status"].Value = description.Status;
            updateCommand.Parameters["$result"].Value = (object?)description.ResultJson ?? DBNull.Value;
            updateCommand.Parameters["$success"].Value = description.IsSuccess is { } updatedSuccess
                ? (updatedSuccess ? 1 : 0)
                : DBNull.Value;
            updateCommand.Parameters["$errors"].Value = (object?)description.ErrorsJson ?? DBNull.Value;
            updateCommand.Parameters["$processed"].Value = FormatTimestamp(importedProcessedAt);
            updateCommand.Parameters["$id"].Value = existingId.Value;
            updateCommand.ExecuteNonQuery();
        }

        // Attach the stored descriptions to the bookmarks of this import.
        using var linkCommand = connection.CreateCommand();
        linkCommand.Transaction = transaction;
        linkCommand.CommandText = """
            UPDATE bookmarks
            SET description_id = (
                SELECT d.id
                FROM descriptions d
                WHERE d.url = bookmarks.url
                ORDER BY (d.status = $processed AND IFNULL(d.is_success, 0) = 1) DESC,
                         IFNULL(d.processed_at, '') DESC,
                         d.id DESC
                LIMIT 1)
            WHERE document_id = $document
              AND description_id IS NULL
              AND EXISTS (SELECT 1 FROM descriptions d WHERE d.url = bookmarks.url);
            """;
        linkCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
        linkCommand.Parameters.AddWithValue("$document", documentId);
        linkCommand.ExecuteNonQuery();
    }

    /// <summary>Renders the document's JSON into a string.</summary>
    public string ExportJson(long documentId)
    {
        using var buffer = new MemoryStream();
        ExportJson(documentId, buffer);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Writes the document's JSON to a stream.</summary>
    public void ExportJson(long documentId, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        using var connection = OpenConnection();
        var document = ReadDocumentRow(connection, documentId)
            ?? throw new InvalidOperationException($"Document {documentId} was not found in the database.");

        var rows = ReadNodeRows(connection, documentId);
        var childrenLookup = BuildChildrenLookup(rows);
        var roots = rows.Where(row => row.ParentId is null).OrderBy(row => row.Position).ToList();

        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions
        {
            Indented = false,
            SkipValidation = true,
        });

        WritePayload(writer, document, roots, childrenLookup);
        writer.Flush();
    }

    /// <summary>
    /// Writes the document as a self-contained export: the metadata of the import, one entry per
    /// collected description and the original bookmark payload under <c>data</c>.
    /// </summary>
    public void ExportJsonWithDescriptions(long documentId, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        using var connection = OpenConnection();
        var document = ReadDocumentRow(connection, documentId)
            ?? throw new InvalidOperationException($"Document {documentId} was not found in the database.");

        var rows = ReadNodeRows(connection, documentId);
        var childrenLookup = BuildChildrenLookup(rows);
        var roots = rows.Where(row => row.ParentId is null).OrderBy(row => row.Position).ToList();
        var descriptions = ReadExportDescriptions(connection, documentId);

        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions
        {
            Indented = false,
            SkipValidation = true,
        });

        writer.WriteStartObject();
        writer.WriteString("format", "bookmarks-reader");
        writer.WriteNumber("formatVersion", 1);

        writer.WritePropertyName("meta");
        WriteMeta(writer, document);

        writer.WritePropertyName("descriptions");
        writer.WriteStartObject();
        foreach (var description in descriptions)
        {
            writer.WritePropertyName(description.Url);
            WriteDescription(writer, description);
        }

        writer.WriteEndObject();

        writer.WritePropertyName("data");
        WritePayload(writer, document, roots, childrenLookup);
        writer.WriteEndObject();
        writer.Flush();
    }

    private static void WritePayload(
        Utf8JsonWriter writer,
        DocumentRow document,
        List<NodeRow> roots,
        Dictionary<long, List<NodeRow>> childrenLookup)
    {
        switch (document.RootKind)
        {
            case RootKinds.Array:
                writer.WriteStartArray();
                foreach (var root in roots)
                {
                    WriteNode(writer, root, childrenLookup);
                }

                writer.WriteEndArray();
                break;

            case RootKinds.RootsObject:
                WriteRootsObject(writer, document, roots, childrenLookup);
                break;

            case RootKinds.Object:
                if (roots.Count != 1)
                {
                    throw new InvalidDataException(
                        $"Document {document.RootKind}: expected a single root node, found {roots.Count}.");
                }

                WriteNode(writer, roots[0], childrenLookup);
                break;

            default:
                throw new InvalidDataException($"Unknown root kind \"{document.RootKind}\".");
        }
    }

    private static void WriteMeta(Utf8JsonWriter writer, DocumentRow document)
    {
        writer.WriteStartObject();

        // Fields stored at import time come first; the values that describe the export win.
        if (!string.IsNullOrWhiteSpace(document.MetaJson))
        {
            using var meta = JsonDocument.Parse(document.MetaJson);

            foreach (var property in meta.RootElement.EnumerateObject())
            {
                if (MetaOverrides.Contains(property.Name))
                {
                    continue;
                }

                writer.WritePropertyName(property.Name);
                writer.WriteRawValue(property.Value.GetRawText(), skipInputValidation: true);
            }
        }

        if (document.Code is not null)
        {
            writer.WriteString("code", document.Code);
        }

        writer.WriteString("importedAt", FormatTimestamp(document.ImportedAt));

        if (document.SourceName is not null)
        {
            writer.WriteString("sourceName", document.SourceName);
        }

        writer.WriteNumber("nodeCount", document.NodeCount);
        writer.WriteNumber("folderCount", document.FolderCount);
        writer.WriteNumber("bookmarkCount", document.BookmarkCount);
        writer.WriteString("exportedAt", FormatTimestamp(DateTimeOffset.UtcNow));
        writer.WriteEndObject();
    }

    private static void WriteDescription(Utf8JsonWriter writer, ExportDescriptionRow description)
    {
        writer.WriteStartObject();
        writer.WriteString("status", description.Status);

        if (description.IsSuccess is { } success)
        {
            writer.WriteBoolean("isSuccess", success);
        }

        if (description.CreatedAt is { } createdAt)
        {
            writer.WriteString("createdAt", FormatTimestamp(createdAt));
        }

        if (description.ProcessedAt is { } processedAt)
        {
            writer.WriteString("processedAt", FormatTimestamp(processedAt));
        }

        WriteJsonValue(writer, "result", description.ResultJson);
        WriteJsonValue(writer, "errors", description.ErrorsJson);

        writer.WriteEndObject();
    }

    /// <summary>
    /// Writes stored JSON as is. Some rows keep a plain error message instead of JSON, so anything
    /// that does not parse is written as a string and the export stays valid.
    /// </summary>
    private static void WriteJsonValue(Utf8JsonWriter writer, string property, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        writer.WritePropertyName(property);

        try
        {
            using var document = JsonDocument.Parse(value);
            writer.WriteRawValue(value, skipInputValidation: true);
        }
        catch (JsonException)
        {
            writer.WriteStringValue(value);
        }
    }

    private static List<ExportDescriptionRow> ReadExportDescriptions(SqliteConnection connection, long documentId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT url, status, is_success, result_json, errors_json, created_at, processed_at
            FROM (
                SELECT d.id, d.url, d.status, d.is_success, d.result_json, d.errors_json,
                       d.created_at, d.processed_at,
                       ROW_NUMBER() OVER (
                           PARTITION BY d.url
                           ORDER BY (d.status = $processed AND IFNULL(d.is_success, 0) = 1) DESC,
                                    IFNULL(d.processed_at, '') DESC,
                                    d.id DESC) AS rn
                FROM descriptions d
                WHERE d.status = $processed
                  AND EXISTS (
                      SELECT 1 FROM bookmarks b
                      WHERE b.document_id = $document AND b.url = d.url))
            WHERE rn = 1
            ORDER BY url;
            """;
        command.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
        command.Parameters.AddWithValue("$document", documentId);

        var items = new List<ExportDescriptionRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new ExportDescriptionRow(
                Url: reader.GetString(0),
                Status: reader.GetString(1),
                IsSuccess: reader.IsDBNull(2) ? null : reader.GetInt64(2) == 1,
                ResultJson: reader.IsDBNull(3) ? null : reader.GetString(3),
                ErrorsJson: reader.IsDBNull(4) ? null : reader.GetString(4),
                CreatedAt: ParseTimestamp(reader.GetString(5)),
                ProcessedAt: reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6))));
        }

        return items;
    }

    /// <summary>Writes the document's JSON to a file.</summary>
    public void ExportJsonToFile(long documentId, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024);
        ExportJson(documentId, stream);
    }

    /// <summary>List of imported documents, newest first.</summary>
    public IReadOnlyList<StoredDocument> GetDocuments()
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, code, source_path, source_name, length_bytes, sha256, root_kind,
                   imported_at, node_count, folder_count, bookmark_count
            FROM documents
            ORDER BY id DESC;
            """;

        var result = new List<StoredDocument>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(ReadStoredDocument(reader));
        }

        return result;
    }

    public StoredDocument? GetDocument(long documentId)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, code, source_path, source_name, length_bytes, sha256, root_kind,
                   imported_at, node_count, folder_count, bookmark_count
            FROM documents
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", documentId);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadStoredDocument(reader) : null;
    }

    /// <summary>Finds an imported document by its import code.</summary>
    public StoredDocument? GetDocumentByCode(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, code, source_path, source_name, length_bytes, sha256, root_kind,
                   imported_at, node_count, folder_count, bookmark_count
            FROM documents
            WHERE code = $code COLLATE BINARY;
            """;
        command.Parameters.AddWithValue("$code", code);

        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadStoredDocument(reader) : null;
    }

    /// <summary>Deletes a document together with all of its nodes.</summary>
    public bool DeleteDocument(long documentId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM documents WHERE id = $id;";
        command.Parameters.AddWithValue("$id", documentId);
        var deleted = command.ExecuteNonQuery() > 0;

        if (deleted)
        {
            DeleteOrphanDescriptions(connection, transaction);
        }

        transaction.Commit();
        return deleted;
    }

    /// <summary>
    /// Deletes every import and all of its nodes, leaving an empty but usable database.
    /// Returns the number of removed imports.
    /// </summary>
    public int DeleteAllImports()
    {
        Initialize();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        int importCount;
        using (var countCommand = connection.CreateCommand())
        {
            countCommand.Transaction = transaction;
            countCommand.CommandText = "SELECT COUNT(*) FROM documents;";
            importCount = Convert.ToInt32(countCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using (var deleteCommand = connection.CreateCommand())
        {
            deleteCommand.Transaction = transaction;
            deleteCommand.CommandText = "DELETE FROM documents;";
            deleteCommand.ExecuteNonQuery();
        }

        transaction.Commit();
        return importCount;
    }

    /// <summary>
    /// Moves every description stuck in <c>InProcess</c> back to <c>NotProcessed</c>, so an interrupted
    /// run can be restarted. Returns the number of affected rows.
    /// </summary>
    public int ResetInProcessDescriptions()
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE descriptions
            SET status = $pending
            WHERE status = $inProcess;
            """;
        command.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
        command.Parameters.AddWithValue("$inProcess", DescriptionStatus.InProcess);
        return command.ExecuteNonQuery();
    }

    /// <summary>
    /// Links bookmarks that have no description to already processed descriptions with the same URL,
    /// then creates one pending description per remaining URL. Returns the number of created rows.
    /// </summary>
    public int CreateDescriptionsForUnlinkedBookmarks(long? documentId = null)
    {
        Initialize();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var linkCommand = connection.CreateCommand())
        {
            linkCommand.Transaction = transaction;
            linkCommand.CommandText = """
                UPDATE bookmarks
                SET description_id = (
                    SELECT d.id
                    FROM descriptions d
                    WHERE d.url = bookmarks.url
                      AND d.status = $processed
                      AND IFNULL(d.is_success, 0) = 1
                    ORDER BY d.id
                    LIMIT 1)
                WHERE description_id IS NULL
                  AND url IS NOT NULL
                  AND url <> ''
                  AND ($document IS NULL OR document_id = $document)
                  AND EXISTS (
                      SELECT 1
                      FROM descriptions d
                      WHERE d.url = bookmarks.url
                        AND d.status = $processed
                        AND IFNULL(d.is_success, 0) = 1);
                """;
            linkCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            linkCommand.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);
            linkCommand.ExecuteNonQuery();
        }

        int created;

        using (var insertCommand = connection.CreateCommand())
        {
            insertCommand.Transaction = transaction;
            insertCommand.CommandText = """
                INSERT INTO descriptions (url, status, created_at)
                SELECT DISTINCT b.url, $pending, $createdAt
                FROM bookmarks b
                WHERE b.description_id IS NULL
                  AND b.url IS NOT NULL
                  AND b.url <> ''
                  AND ($document IS NULL OR b.document_id = $document)
                  AND NOT EXISTS (SELECT 1 FROM descriptions d WHERE d.url = b.url);
                """;
            insertCommand.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
            insertCommand.Parameters.AddWithValue("$createdAt", FormatTimestamp(DateTimeOffset.UtcNow));
            insertCommand.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);
            created = insertCommand.ExecuteNonQuery();
        }

        BackfillDescriptionVideoIds(connection, transaction);

        transaction.Commit();
        return created;
    }

    /// <summary>Returns the next pending description by identifier, or <see langword="null"/> when none is left.</summary>
    public DescriptionWorkItem? GetNextPendingDescription(long? documentId = null)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, url
            FROM descriptions
            WHERE status = $pending
              AND ($document IS NULL OR EXISTS (
                  SELECT 1
                  FROM bookmarks b
                  WHERE b.document_id = $document AND b.url = descriptions.url))
            ORDER BY id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
        command.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);

        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new DescriptionWorkItem(reader.GetInt64(0), reader.GetString(1))
            : null;
    }


    /// <summary>Number of pending descriptions that belong to the import (or to all imports).</summary>
    public int CountPendingDescriptions(long? documentId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM descriptions
            WHERE status = $pending
              AND ($document IS NULL OR EXISTS (
                  SELECT 1 FROM bookmarks b
                  WHERE b.document_id = $document AND b.url = descriptions.url));
            """;
        command.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
        command.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);

        return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
    /// <summary>Marks a pending description as being processed right now.</summary>
    /// <returns><see langword="true"/> when the status was actually changed.</returns>
    public bool MarkDescriptionInProcess(long descriptionId)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE descriptions
            SET status = $inProcess
            WHERE id = $id AND status = $pending;
            """;
        command.Parameters.AddWithValue("$inProcess", DescriptionStatus.InProcess);
        command.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
        command.Parameters.AddWithValue("$id", descriptionId);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Moves one <c>InProcess</c> description back to <c>NotProcessed</c>, so an interrupted run
    /// does not leave the row unusable for the next run.
    /// </summary>
    public bool ReturnDescriptionToPending(long descriptionId)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE descriptions
            SET status = $pending
            WHERE id = $id AND status = $inProcess;
            """;
        command.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
        command.Parameters.AddWithValue("$inProcess", DescriptionStatus.InProcess);
        command.Parameters.AddWithValue("$id", descriptionId);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Moves the descriptions of one import back to <c>NotProcessed</c> and unlinks them from the
    /// bookmarks, so a restart collects them again. With <paramref name="onlyFailed"/> only rows
    /// stored with <c>is_success = 0</c> are reset; successful results are kept.
    /// </summary>
    /// <returns>The number of descriptions returned to the queue.</returns>
    public int ResetDescriptionsForDocument(long documentId, bool onlyFailed)
    {
        Initialize();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        const string filter = """
            FROM descriptions d
            WHERE d.status = $processed
              AND ($onlyFailed = 0 OR IFNULL(d.is_success, 0) = 0)
              AND EXISTS (
                  SELECT 1 FROM bookmarks b
                  WHERE b.document_id = $document AND b.url = d.url)
            """;

        using (var deleteChildrenCommand = connection.CreateCommand())
        {
            deleteChildrenCommand.Transaction = transaction;
            deleteChildrenCommand.CommandText = $"""
                DELETE FROM descriptions
                WHERE parent_description_id IN (SELECT d.id {filter});
                """;
            deleteChildrenCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            deleteChildrenCommand.Parameters.AddWithValue("$onlyFailed", onlyFailed ? 1 : 0);
            deleteChildrenCommand.Parameters.AddWithValue("$document", documentId);
            deleteChildrenCommand.ExecuteNonQuery();
        }

        int affected;
        using (var resetCommand = connection.CreateCommand())
        {
            resetCommand.Transaction = transaction;
            resetCommand.CommandText = $"""
                UPDATE descriptions
                SET status = $pending,
                    result_json = NULL,
                    is_success = NULL,
                    errors_json = NULL,
                    processed_at = NULL
                WHERE id IN (SELECT d.id {filter});
                """;
            resetCommand.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
            resetCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            resetCommand.Parameters.AddWithValue("$onlyFailed", onlyFailed ? 1 : 0);
            resetCommand.Parameters.AddWithValue("$document", documentId);
            affected = resetCommand.ExecuteNonQuery();
        }

        using (var unlinkCommand = connection.CreateCommand())
        {
            unlinkCommand.Transaction = transaction;
            unlinkCommand.CommandText = $"""
                UPDATE bookmarks
                SET description_id = NULL
                WHERE document_id = $document
                  AND description_id IN (SELECT d.id {filter});
                """;
            unlinkCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            unlinkCommand.Parameters.AddWithValue("$onlyFailed", onlyFailed ? 1 : 0);
            unlinkCommand.Parameters.AddWithValue("$document", documentId);
            unlinkCommand.ExecuteNonQuery();
        }

        transaction.Commit();
        return affected;
    }

    /// <summary>
    /// Number of records a collection run would actually handle: queued descriptions plus links that
    /// have no description yet. Zero means a run would finish immediately without any result.
    /// </summary>
    public int CountPendingWork(long? documentId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                (SELECT COUNT(*)
                 FROM descriptions d
                 WHERE d.status = $pending
                   AND ($document IS NULL OR EXISTS (
                       SELECT 1 FROM bookmarks b
                       WHERE b.document_id = $document AND b.url = d.url)))
              + (SELECT COUNT(*)
                 FROM (
                     SELECT DISTINCT b.url
                     FROM bookmarks b
                     WHERE b.description_id IS NULL
                       AND b.url IS NOT NULL
                       AND b.url <> ''
                       AND ($document IS NULL OR b.document_id = $document)
                       AND NOT EXISTS (SELECT 1 FROM descriptions d WHERE d.url = b.url)));
            """;
        command.Parameters.AddWithValue("$pending", DescriptionStatus.NotProcessed);
        command.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Number of descriptions stored as failed for the import (or for all imports).</summary>
    public int CountFailedDescriptions(long? documentId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM descriptions d
            WHERE d.status = $processed
              AND IFNULL(d.is_success, 0) = 0
              AND ($document IS NULL OR EXISTS (
                  SELECT 1 FROM bookmarks b
                  WHERE b.document_id = $document AND b.url = d.url));
            """;
        command.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
        command.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Finds a processed description with the same URL, ignoring the row being processed.</summary>
    public long? FindProcessedDescriptionId(string url, long excludeDescriptionId)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id
            FROM descriptions
            WHERE url = $url
              AND status = $processed
              AND IFNULL(is_success, 0) = 1
              AND id <> $exclude
            ORDER BY id
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
        command.Parameters.AddWithValue("$exclude", excludeDescriptionId);

        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : (long)result;
    }

    /// <summary>
    /// Stores the processor result and moves the description to <c>Processed</c>. Child
    /// descriptions of a playlist or channel are replaced with the given items in one transaction.
    /// </summary>
    public bool CompleteDescription(
        long descriptionId,
        string? content,
        bool isSuccess,
        string? errors,
        DateTimeOffset processedAt,
        IReadOnlyList<ChildDescriptionInput>? children = null)
    {
        Initialize();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        int affected;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE descriptions
                SET status = $processed,
                    result_json = $content,
                    is_success = $success,
                    errors_json = $errors,
                    processed_at = $processedAt
                WHERE id = $id AND status = $inProcess;
                """;
            command.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            command.Parameters.AddWithValue("$inProcess", DescriptionStatus.InProcess);
            command.Parameters.AddWithValue("$content", (object?)content ?? DBNull.Value);
            command.Parameters.AddWithValue("$success", isSuccess ? 1 : 0);
            command.Parameters.AddWithValue("$errors", (object?)errors ?? DBNull.Value);
            command.Parameters.AddWithValue("$processedAt", FormatTimestamp(processedAt));
            command.Parameters.AddWithValue("$id", descriptionId);
            affected = command.ExecuteNonQuery();
        }

        if (affected == 0)
        {
            return false;
        }

        using (var deleteCommand = connection.CreateCommand())
        {
            deleteCommand.Transaction = transaction;
            deleteCommand.CommandText = "DELETE FROM descriptions WHERE parent_description_id = $parent;";
            deleteCommand.Parameters.AddWithValue("$parent", descriptionId);
            deleteCommand.ExecuteNonQuery();
        }

        if (children is { Count: > 0 })
        {
            var timestamp = FormatTimestamp(processedAt);
            using var insertCommand = connection.CreateCommand();
            insertCommand.Transaction = transaction;
            insertCommand.CommandText = """
                INSERT INTO descriptions
                    (url, video_id, parent_description_id, position, status, result_json,
                     is_success, errors_json, created_at, processed_at)
                VALUES
                    ($url, $video, $parent, $position, $processed, $result, 1, NULL, $created, $processedAt);
                """;
            insertCommand.Parameters.Add("$url", SqliteType.Text);
            insertCommand.Parameters.Add("$video", SqliteType.Text);
            insertCommand.Parameters.AddWithValue("$parent", descriptionId);
            insertCommand.Parameters.Add("$position", SqliteType.Integer);
            insertCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            insertCommand.Parameters.Add("$result", SqliteType.Text);
            insertCommand.Parameters.AddWithValue("$created", timestamp);
            insertCommand.Parameters.AddWithValue("$processedAt", timestamp);

            foreach (var child in children)
            {
                insertCommand.Parameters["$url"].Value = child.Url;
                insertCommand.Parameters["$video"].Value = child.VideoId;
                insertCommand.Parameters["$position"].Value = child.Position;
                insertCommand.Parameters["$result"].Value = child.ResultJson;
                insertCommand.ExecuteNonQuery();
            }
        }

        transaction.Commit();
        return true;
    }

    /// <summary>Attaches a description to every bookmark with the same URL that has none yet.</summary>
    public int LinkBookmarksToDescription(long descriptionId, string url)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE bookmarks
            SET description_id = $id
            WHERE url = $url AND description_id IS NULL;
            """;
        command.Parameters.AddWithValue("$id", descriptionId);
        command.Parameters.AddWithValue("$url", url);
        return command.ExecuteNonQuery();
    }

    /// <summary>Deletes a description row that was superseded by an already processed one.</summary>
    public bool DeleteDescription(long descriptionId)
    {
        Initialize();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM descriptions WHERE id = $id;";
        command.Parameters.AddWithValue("$id", descriptionId);
        return command.ExecuteNonQuery() > 0;
    }

    /// <summary>
    /// Counts folders, links and processing results for one import
    /// (<paramref name="documentId"/> is <see langword="null"/> for all imports).
    /// </summary>
    public ImportStatistics GetStatistics(long? documentId)
    {
        Initialize();

        using var connection = OpenConnection();
        var documentParameter = (object?)documentId ?? DBNull.Value;

        DateTimeOffset? lastProcessedAt;
        using (var referenceCommand = connection.CreateCommand())
        {
            referenceCommand.CommandText = """
                SELECT MAX(d.processed_at)
                FROM bookmarks b
                JOIN descriptions d ON d.id = b.description_id
                WHERE b.url IS NOT NULL AND b.url <> ''
                  AND ($document IS NULL OR b.document_id = $document);
                """;
            referenceCommand.Parameters.AddWithValue("$document", documentParameter);
            lastProcessedAt = referenceCommand.ExecuteScalar() switch
            {
                string value => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                _ => null,
            };
        }

        long folders;
        using (var folderCommand = connection.CreateCommand())
        {
            folderCommand.CommandText = "SELECT COUNT(*) FROM folders WHERE $document IS NULL OR document_id = $document;";
            folderCommand.Parameters.AddWithValue("$document", documentParameter);
            folders = Convert.ToInt64(folderCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        long links;
        long successTotal;
        long failedTotal;
        long successLast24Hours;
        long failedLast24Hours;
        long successLastHour;
        long failedLastHour;

        using (var statisticsCommand = connection.CreateCommand())
        {
            statisticsCommand.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN d.status = $processed AND d.is_success = 1 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN d.status = $processed AND d.is_success = 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN d.status = $processed AND d.is_success = 1 AND d.processed_at >= $from24 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN d.status = $processed AND d.is_success = 0 AND d.processed_at >= $from24 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN d.status = $processed AND d.is_success = 1 AND d.processed_at >= $from1 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN d.status = $processed AND d.is_success = 0 AND d.processed_at >= $from1 THEN 1 ELSE 0 END), 0)
                FROM bookmarks b
                LEFT JOIN descriptions d ON d.id = b.description_id
                WHERE b.url IS NOT NULL AND b.url <> ''
                  AND ($document IS NULL OR b.document_id = $document);
                """;
            statisticsCommand.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
            statisticsCommand.Parameters.AddWithValue("$document", documentParameter);
            statisticsCommand.Parameters.AddWithValue(
                "$from24",
                lastProcessedAt is { } reference24 ? FormatTimestamp(reference24.AddHours(-24)) : DBNull.Value);
            statisticsCommand.Parameters.AddWithValue(
                "$from1",
                lastProcessedAt is { } reference1 ? FormatTimestamp(reference1.AddHours(-1)) : DBNull.Value);

            using var reader = statisticsCommand.ExecuteReader();
            reader.Read();
            links = reader.GetInt64(0);
            successTotal = reader.GetInt64(1);
            failedTotal = reader.GetInt64(2);
            successLast24Hours = reader.GetInt64(3);
            failedLast24Hours = reader.GetInt64(4);
            successLastHour = reader.GetInt64(5);
            failedLastHour = reader.GetInt64(6);
        }

        return new ImportStatistics(
            folders,
            links,
            successTotal,
            failedTotal,
            successLast24Hours,
            failedLast24Hours,
            successLastHour,
            failedLastHour,
            lastProcessedAt);
    }

    /// <summary>Inserts or updates the transcript of a video.</summary>
    public TranscriptWriteResult SaveTranscript(TranscriptRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.VideoId);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.Url);

        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        long? existingId = null;
        using (var findCommand = connection.CreateCommand())
        {
            findCommand.Transaction = transaction;
            findCommand.CommandText = "SELECT id FROM transcripts WHERE video_id = $videoId;";
            findCommand.Parameters.AddWithValue("$videoId", record.VideoId);

            var result = findCommand.ExecuteScalar();
            if (result is not null and not DBNull)
            {
                existingId = (long)result;
            }
        }

        var receivedAt = FormatTimestamp(DateTimeOffset.UtcNow);

        if (existingId is long id)
        {
            using var updateCommand = connection.CreateCommand();
            updateCommand.Transaction = transaction;
            updateCommand.CommandText = """
                UPDATE transcripts
                SET url = $url,
                    language = $language,
                    is_auto_generated = $auto,
                    text = $text,
                    segments_json = $segments,
                    captured_at = $captured,
                    received_at = $received,
                    status = $status
                WHERE id = $id;
                """;
            AddTranscriptParameters(updateCommand, record, receivedAt);
            updateCommand.Parameters.AddWithValue("$id", id);
            updateCommand.ExecuteNonQuery();
            transaction.Commit();
            return new TranscriptWriteResult(id, Created: false);
        }

        long newId;
        using (var insertCommand = connection.CreateCommand())
        {
            insertCommand.Transaction = transaction;
            insertCommand.CommandText = """
                INSERT INTO transcripts
                    (video_id, url, language, is_auto_generated, text, segments_json, captured_at, received_at, status)
                VALUES
                    ($videoId, $url, $language, $auto, $text, $segments, $captured, $received, $status);
                SELECT last_insert_rowid();
                """;
            AddTranscriptParameters(insertCommand, record, receivedAt);
            newId = (long)insertCommand.ExecuteScalar()!;
        }

        transaction.Commit();
        return new TranscriptWriteResult(newId, Created: true);
    }

    /// <summary>Returns the stored transcript of a video, or <see langword="null"/>.</summary>
    public TranscriptRecord? GetTranscript(string videoId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoId);
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT video_id, url, language, is_auto_generated, text, segments_json, captured_at, status
            FROM transcripts
            WHERE video_id = $videoId;
            """;
        command.Parameters.AddWithValue("$videoId", videoId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new TranscriptRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3) == 1,
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            reader.IsDBNull(7) ? TranscriptStatus.Collected : reader.GetString(7));
    }

    /// <summary>Number of bookmarks that point to the same video (same URL or containing the video id).</summary>
    public int CountBookmarksForVideo(string url, string videoId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoId);
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM bookmarks
            WHERE url = $url OR url LIKE '%' || $videoId || '%';
            """;
        command.Parameters.AddWithValue("$url", url);
        command.Parameters.AddWithValue("$videoId", videoId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Status of the stored transcript for each of the given video identifiers.</summary>
    public IReadOnlyDictionary<string, string> GetTranscriptStatuses(IReadOnlyCollection<string> videoIds)
    {
        Initialize();

        var known = new Dictionary<string, string>(StringComparer.Ordinal);

        if (videoIds.Count == 0)
        {
            return known;
        }

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();

        var names = new List<string>(videoIds.Count);
        var index = 0;

        foreach (var videoId in videoIds)
        {
            var name = "$v" + index.ToString(CultureInfo.InvariantCulture);
            names.Add(name);
            command.Parameters.AddWithValue(name, videoId);
            index++;
        }

        command.CommandText =
            $"SELECT video_id, COALESCE(status, '{TranscriptStatus.Collected}') FROM transcripts " +
            $"WHERE video_id IN ({string.Join(", ", names)});";

        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            known[reader.GetString(0)] = reader.GetString(1);
        }

        return known;
    }

    /// <summary>Transcript of the video a bookmark points to, or <see langword="null"/> when there is none.</summary>
    public TranscriptRecord? GetTranscriptByBookmark(long bookmarkId)
    {
        Initialize();

        string? url;

        using (var connection = OpenConnection())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT url FROM bookmarks WHERE id = $id;";
            command.Parameters.AddWithValue("$id", bookmarkId);
            url = command.ExecuteScalar() as string;
        }

        if (string.IsNullOrWhiteSpace(url) || !YoutubeUrlParser.TryGetVideoId(url, out var videoId))
        {
            return null;
        }

        return GetTranscript(videoId);
    }

    private static void AddTranscriptParameters(SqliteCommand command, TranscriptRecord record, string receivedAt)
    {
        command.Parameters.AddWithValue("$videoId", record.VideoId);
        command.Parameters.AddWithValue("$url", record.Url);
        command.Parameters.AddWithValue("$language", (object?)record.Language ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$auto",
            record.IsAutoGenerated is { } isAutoGenerated ? (isAutoGenerated ? 1 : 0) : DBNull.Value);
        command.Parameters.AddWithValue("$text", record.Text);
        command.Parameters.AddWithValue("$segments", (object?)record.SegmentsJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$captured", FormatTimestamp(record.CapturedAt));
        command.Parameters.AddWithValue("$received", receivedAt);
        command.Parameters.AddWithValue(
            "$status",
            string.IsNullOrWhiteSpace(record.Status) ? TranscriptStatus.Collected : record.Status);
    }

    /// <summary>
    /// Transcript backlog of one scope, counted by distinct YouTube video: videos without any row,
    /// videos with a captured transcript and videos marked as having no transcript.
    /// </summary>
    /// <param name="documentId">Import to count, or <see langword="null"/> for the whole database.</param>
    public TranscriptWorkInfo CountTranscriptWork(long? documentId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH scoped AS (
                SELECT DISTINCT d.video_id AS video_id
                FROM descriptions d
                WHERE d.video_id IS NOT NULL
                  AND d.video_id <> ''
                  AND ($document IS NULL
                       OR EXISTS (
                           SELECT 1 FROM bookmarks b
                           WHERE b.document_id = $document
                             AND (b.url = d.url
                                  OR (d.parent_description_id IS NOT NULL
                                      AND b.description_id = d.parent_description_id))))
            )
            SELECT
                COALESCE(SUM(CASE WHEN t.video_id IS NULL THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN t.video_id IS NOT NULL
                                   AND COALESCE(t.status, 'Collected') = $collected
                                  THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN t.status = $unavailable THEN 1 ELSE 0 END), 0)
            FROM scoped s
            LEFT JOIN transcripts t ON t.video_id = s.video_id;
            """;
        command.Parameters.AddWithValue("$document", (object?)documentId ?? DBNull.Value);
        command.Parameters.AddWithValue("$collected", TranscriptStatus.Collected);
        command.Parameters.AddWithValue("$unavailable", TranscriptStatus.Unavailable);

        using var reader = command.ExecuteReader();
        reader.Read();

        return new TranscriptWorkInfo(
            Convert.ToInt32(reader.GetInt64(0), CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetInt64(1), CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetInt64(2), CultureInfo.InvariantCulture));
    }

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA synchronous=NORMAL;";
        command.ExecuteNonQuery();

        return connection;
    }

    private static long InsertDocumentRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string code,
        string? sourcePath,
        string? sourceName,
        long? length,
        string? sha256,
        string rootKind,
        string? rootPropsJson,
        int? rootsOrdinal,
        string? metaJson)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO documents
                (code, source_path, source_name, length_bytes, sha256, root_kind, root_props_json, roots_ordinal, meta_json, imported_at)
            VALUES
                ($code, $path, $name, $length, $sha256, $kind, $rootProps, $rootsOrdinal, $meta, $importedAt);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("$code", code);
        command.Parameters.AddWithValue("$path", (object?)sourcePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$name", (object?)sourceName ?? DBNull.Value);
        command.Parameters.AddWithValue("$length", (object?)length ?? DBNull.Value);
        command.Parameters.AddWithValue("$sha256", (object?)sha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$kind", rootKind);
        command.Parameters.AddWithValue("$rootProps", (object?)rootPropsJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$rootsOrdinal", (object?)rootsOrdinal ?? DBNull.Value);
        command.Parameters.AddWithValue("$meta", (object?)metaJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$importedAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        return (long)command.ExecuteScalar()!;
    }

    private static SqliteCommand CreateFolderInsertCommand(SqliteConnection connection, SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO folders
                (id, document_id, parent_id, position, depth, root_key, chrome_id, parent_chrome_id, title,
                 date_added, date_group_modified, syncing, folder_type, index_value, children_ordinal,
                 props_json, raw_json)
            VALUES
                ($rowId, $document, $parent, $position, $depth, $rootKey, $chromeId, $parentChromeId, $title,
                 $dateAdded, $dateGroupModified, $syncing, $folderType, $indexValue, $childrenOrdinal,
                 $props, $raw);
            """;

        command.Parameters.Add("$rowId", SqliteType.Integer);
        command.Parameters.Add("$document", SqliteType.Integer);
        command.Parameters.Add("$parent", SqliteType.Integer);
        command.Parameters.Add("$position", SqliteType.Integer);
        command.Parameters.Add("$depth", SqliteType.Integer);
        command.Parameters.Add("$rootKey", SqliteType.Text);
        command.Parameters.Add("$chromeId", SqliteType.Text);
        command.Parameters.Add("$parentChromeId", SqliteType.Text);
        command.Parameters.Add("$title", SqliteType.Text);
        command.Parameters.Add("$dateAdded", SqliteType.Integer);
        command.Parameters.Add("$dateGroupModified", SqliteType.Integer);
        command.Parameters.Add("$syncing", SqliteType.Integer);
        command.Parameters.Add("$folderType", SqliteType.Text);
        command.Parameters.Add("$indexValue", SqliteType.Integer);
        command.Parameters.Add("$childrenOrdinal", SqliteType.Integer);
        command.Parameters.Add("$props", SqliteType.Text);
        command.Parameters.Add("$raw", SqliteType.Text);
        return command;
    }

    private static void InsertFolder(
        SqliteCommand command,
        long rowId,
        long documentId,
        PendingNode pending,
        BookmarkItem item,
        string propsJson,
        int childrenOrdinal,
        string? rawJson)
    {
        command.Parameters["$rowId"].Value = rowId;
        command.Parameters["$document"].Value = documentId;
        command.Parameters["$parent"].Value = (object?)pending.ParentRowId ?? DBNull.Value;
        command.Parameters["$position"].Value = pending.Position;
        command.Parameters["$depth"].Value = pending.Depth;
        command.Parameters["$rootKey"].Value = (object?)item.RootKey ?? DBNull.Value;
        command.Parameters["$chromeId"].Value = (object?)item.Id ?? DBNull.Value;
        command.Parameters["$parentChromeId"].Value = (object?)item.ParentId ?? DBNull.Value;
        command.Parameters["$title"].Value = (object?)item.Title ?? DBNull.Value;
        command.Parameters["$dateAdded"].Value = (object?)item.DateAddedMilliseconds ?? DBNull.Value;
        command.Parameters["$dateGroupModified"].Value = (object?)item.DateGroupModifiedMilliseconds ?? DBNull.Value;
        command.Parameters["$syncing"].Value = item.Syncing is { } syncing ? (syncing ? 1 : 0) : DBNull.Value;
        command.Parameters["$folderType"].Value = (object?)item.FolderType ?? DBNull.Value;
        command.Parameters["$indexValue"].Value = (object?)item.Index ?? DBNull.Value;
        command.Parameters["$childrenOrdinal"].Value = childrenOrdinal;
        command.Parameters["$props"].Value = propsJson;
        command.Parameters["$raw"].Value = (object?)rawJson ?? DBNull.Value;

        command.ExecuteNonQuery();
    }

    private static SqliteCommand CreateBookmarkInsertCommand(SqliteConnection connection, SqliteTransaction transaction)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO bookmarks
                (id, document_id, folder_id, position, root_key, chrome_id, parent_chrome_id, title, url,
                 date_added, syncing, index_value, props_json, raw_json)
            VALUES
                ($rowId, $document, $folder, $position, $rootKey, $chromeId, $parentChromeId, $title, $url,
                 $dateAdded, $syncing, $indexValue, $props, $raw);
            """;

        command.Parameters.Add("$rowId", SqliteType.Integer);
        command.Parameters.Add("$document", SqliteType.Integer);
        command.Parameters.Add("$folder", SqliteType.Integer);
        command.Parameters.Add("$position", SqliteType.Integer);
        command.Parameters.Add("$rootKey", SqliteType.Text);
        command.Parameters.Add("$chromeId", SqliteType.Text);
        command.Parameters.Add("$parentChromeId", SqliteType.Text);
        command.Parameters.Add("$title", SqliteType.Text);
        command.Parameters.Add("$url", SqliteType.Text);
        command.Parameters.Add("$dateAdded", SqliteType.Integer);
        command.Parameters.Add("$syncing", SqliteType.Integer);
        command.Parameters.Add("$indexValue", SqliteType.Integer);
        command.Parameters.Add("$props", SqliteType.Text);
        command.Parameters.Add("$raw", SqliteType.Text);
        return command;
    }

    private static void InsertBookmark(
        SqliteCommand command,
        long rowId,
        long documentId,
        PendingNode pending,
        BookmarkItem item,
        string propsJson,
        string? rawJson)
    {
        command.Parameters["$rowId"].Value = rowId;
        command.Parameters["$document"].Value = documentId;
        command.Parameters["$folder"].Value = (object?)pending.ParentRowId ?? DBNull.Value;
        command.Parameters["$position"].Value = pending.Position;
        command.Parameters["$rootKey"].Value = (object?)item.RootKey ?? DBNull.Value;
        command.Parameters["$chromeId"].Value = (object?)item.Id ?? DBNull.Value;
        command.Parameters["$parentChromeId"].Value = (object?)item.ParentId ?? DBNull.Value;
        command.Parameters["$title"].Value = (object?)item.Title ?? DBNull.Value;
        command.Parameters["$url"].Value = (object?)item.Url ?? DBNull.Value;
        command.Parameters["$dateAdded"].Value = (object?)item.DateAddedMilliseconds ?? DBNull.Value;
        command.Parameters["$syncing"].Value = item.Syncing is { } syncing ? (syncing ? 1 : 0) : DBNull.Value;
        command.Parameters["$indexValue"].Value = (object?)item.Index ?? DBNull.Value;
        command.Parameters["$props"].Value = propsJson;
        command.Parameters["$raw"].Value = (object?)rawJson ?? DBNull.Value;

        command.ExecuteNonQuery();
    }

    private static long GetNextId(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT COALESCE(MAX(id), 0) + 1 FROM {table};";
        return (long)command.ExecuteScalar()!;
    }

    private static bool HasColumn(SqliteConnection connection, string table, string column)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static long? FindDocumentIdByCode(SqliteConnection connection, string code)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM documents WHERE code = $code COLLATE BINARY LIMIT 1;";
        command.Parameters.AddWithValue("$code", code);

        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : (long)result;
    }

    private static bool IsEmpty(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT NOT EXISTS (SELECT 1 FROM documents);";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 1;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static DocumentRow? ReadDocumentRow(SqliteConnection connection, long documentId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT root_kind, root_props_json, roots_ordinal,
                   code, source_name, imported_at, meta_json,
                   node_count, folder_count, bookmark_count
            FROM documents
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", documentId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new DocumentRow(
            RootKind: reader.GetString(0),
            RootPropsJson: reader.IsDBNull(1) ? null : reader.GetString(1),
            RootsOrdinal: reader.IsDBNull(2) ? null : reader.GetInt32(2),
            Code: reader.IsDBNull(3) ? null : reader.GetString(3),
            SourceName: reader.IsDBNull(4) ? null : reader.GetString(4),
            ImportedAt: ParseTimestamp(reader.GetString(5))!.Value,
            MetaJson: reader.IsDBNull(6) ? null : reader.GetString(6),
            NodeCount: reader.GetInt32(7),
            FolderCount: reader.GetInt32(8),
            BookmarkCount: reader.GetInt32(9));
    }

    private static List<NodeRow> ReadNodeRows(SqliteConnection connection, long documentId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT 1 AS is_folder, id, parent_id, position, children_ordinal, props_json, raw_json, root_key
            FROM folders
            WHERE document_id = $document
            UNION ALL
            SELECT 0, id, folder_id, position, 0, props_json, raw_json, root_key
            FROM bookmarks
            WHERE document_id = $document;
            """;
        command.Parameters.AddWithValue("$document", documentId);

        var rows = new List<NodeRow>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new NodeRow(
                IsFolder: reader.GetInt32(0) == 1,
                Id: reader.GetInt64(1),
                ParentId: reader.IsDBNull(2) ? null : reader.GetInt64(2),
                Position: reader.GetInt32(3),
                ChildrenOrdinal: reader.GetInt32(4),
                PropsJson: reader.GetString(5),
                RawJson: reader.IsDBNull(6) ? null : reader.GetString(6),
                RootKey: reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return rows;
    }

    private static Dictionary<long, List<NodeRow>> BuildChildrenLookup(List<NodeRow> rows)
    {
        var lookup = new Dictionary<long, List<NodeRow>>();

        foreach (var row in rows)
        {
            if (row.ParentId is not { } parentId)
            {
                continue;
            }

            if (!lookup.TryGetValue(parentId, out var children))
            {
                lookup[parentId] = children = new List<NodeRow>();
            }

            children.Add(row);
        }

        foreach (var children in lookup.Values)
        {
            children.Sort(static (left, right) => left.Position.CompareTo(right.Position));
        }

        return lookup;
    }

    private static void WriteNode(Utf8JsonWriter writer, NodeRow row, Dictionary<long, List<NodeRow>> childrenLookup)
    {
        if (row.RawJson is not null)
        {
            writer.WriteRawValue(row.RawJson, skipInputValidation: true);
            return;
        }

        using var propsDocument = JsonDocument.Parse(row.PropsJson);
        writer.WriteStartObject();

        var index = 0;
        var childrenWritten = false;

        foreach (var property in propsDocument.RootElement.EnumerateObject())
        {
            if (!childrenWritten && index == row.ChildrenOrdinal)
            {
                WriteChildren(writer, row, childrenLookup);
                childrenWritten = true;
            }

            writer.WritePropertyName(property.Name);
            writer.WriteRawValue(property.Value.GetRawText(), skipInputValidation: true);
            index++;
        }

        if (!childrenWritten)
        {
            WriteChildren(writer, row, childrenLookup);
        }

        writer.WriteEndObject();
    }

    private static void WriteChildren(Utf8JsonWriter writer, NodeRow row, Dictionary<long, List<NodeRow>> childrenLookup)
    {
        if (!row.IsFolder)
        {
            return;
        }

        writer.WritePropertyName(ChildrenPropertyName);
        writer.WriteStartArray();

        if (childrenLookup.TryGetValue(row.Id, out var children))
        {
            foreach (var child in children)
            {
                WriteNode(writer, child, childrenLookup);
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteRootsObject(
        Utf8JsonWriter writer,
        DocumentRow document,
        List<NodeRow> roots,
        Dictionary<long, List<NodeRow>> childrenLookup)
    {
        using var propsDocument = JsonDocument.Parse(document.RootPropsJson ?? "{}");
        var ordinal = document.RootsOrdinal ?? propsDocument.RootElement.GetPropertyCount();

        writer.WriteStartObject();
        var index = 0;
        var rootsWritten = false;

        foreach (var property in propsDocument.RootElement.EnumerateObject())
        {
            if (!rootsWritten && index == ordinal)
            {
                WriteRootsProperty(writer, roots, childrenLookup);
                rootsWritten = true;
            }

            writer.WritePropertyName(property.Name);
            writer.WriteRawValue(property.Value.GetRawText(), skipInputValidation: true);
            index++;
        }

        if (!rootsWritten)
        {
            WriteRootsProperty(writer, roots, childrenLookup);
        }

        writer.WriteEndObject();
    }

    private static void WriteRootsProperty(
        Utf8JsonWriter writer,
        List<NodeRow> roots,
        Dictionary<long, List<NodeRow>> childrenLookup)
    {
        writer.WritePropertyName(RootsPropertyName);
        writer.WriteStartObject();

        foreach (var root in roots)
        {
            var key = root.RootKey
                ?? throw new InvalidDataException($"Root node {root.Id} has no root_key, so the branch name cannot be restored.");

            writer.WritePropertyName(key);
            WriteNode(writer, root, childrenLookup);
        }

        writer.WriteEndObject();
    }

    private static string DescribeRoot(JsonElement root, out string? rootPropsJson, out int? rootsOrdinal)
    {
        switch (root.ValueKind)
        {
            case JsonValueKind.Array:
                rootPropsJson = null;
                rootsOrdinal = null;
                return RootKinds.Array;

            case JsonValueKind.Object
                when root.TryGetProperty(RootsPropertyName, out var rootsElement) &&
                     rootsElement.ValueKind == JsonValueKind.Object:
                rootPropsJson = BuildObjectJson(root, RootsPropertyName, out var ordinal);
                rootsOrdinal = ordinal;
                return RootKinds.RootsObject;

            case JsonValueKind.Object:
                rootPropsJson = null;
                rootsOrdinal = null;
                return RootKinds.Object;

            default:
                throw new InvalidDataException(
                    $"The bookmarks file root must be a JSON array or object, but {root.ValueKind} was found.");
        }
    }

    /// <summary>
    /// Serializes an object without one property, preserving the order of the rest and the original
    /// value literals. Returns the position of the skipped property among all properties of the object.
    /// </summary>
    private static string BuildObjectJson(JsonElement element, string? skippedPropertyName, out int skippedOrdinal)
    {
        skippedOrdinal = -1;

        if (element.ValueKind != JsonValueKind.Object)
        {
            return "{}";
        }

        var builder = new StringBuilder(128);
        builder.Append('{');

        var ordinal = 0;
        var written = 0;

        foreach (var property in element.EnumerateObject())
        {
            if (skippedPropertyName is not null && property.NameEquals(skippedPropertyName))
            {
                skippedOrdinal = ordinal++;
                continue;
            }

            if (written++ > 0)
            {
                builder.Append(',');
            }

            builder.Append('"')
                .Append(GetQuotedName(property.Name))
                .Append("\":")
                .Append(property.Value.GetRawText());

            ordinal++;
        }

        builder.Append('}');

        if (skippedOrdinal < 0)
        {
            skippedOrdinal = ordinal;
        }

        return builder.ToString();
    }

    private static readonly ConcurrentDictionary<string, string> QuotedNames = new(StringComparer.Ordinal);

    private static string GetQuotedName(string propertyName) => QuotedNames.GetOrAdd(
        propertyName,
        static name => JsonEncodedText.Encode(name, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString());

    private static StoredDocument ReadStoredDocument(SqliteDataReader reader) => new(
        Id: reader.GetInt64(0),
        Code: reader.IsDBNull(1) ? null : reader.GetString(1),
        SourcePath: reader.IsDBNull(2) ? null : reader.GetString(2),
        SourceName: reader.IsDBNull(3) ? null : reader.GetString(3),
        LengthBytes: reader.IsDBNull(4) ? null : reader.GetInt64(4),
        Sha256: reader.IsDBNull(5) ? null : reader.GetString(5),
        RootKind: reader.GetString(6),
        ImportedAt: DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
        NodeCount: reader.GetInt32(8),
        FolderCount: reader.GetInt32(9),
        BookmarkCount: reader.GetInt32(10));

    private readonly record struct PendingNode(BookmarkItem Item, long? ParentRowId, int Position, int Depth);

    private sealed record ExportDescriptionRow(
        string Url,
        string Status,
        bool? IsSuccess,
        string? ResultJson,
        string? ErrorsJson,
        DateTimeOffset? CreatedAt,
        DateTimeOffset? ProcessedAt);

    private static readonly HashSet<string> MetaOverrides = new(StringComparer.Ordinal)
    {
        "code", "importedAt", "sourceName", "nodeCount", "folderCount", "bookmarkCount", "exportedAt",
    };

    private sealed record DocumentRow(
        string RootKind,
        string? RootPropsJson,
        int? RootsOrdinal,
        string? Code,
        string? SourceName,
        DateTimeOffset ImportedAt,
        string? MetaJson,
        int NodeCount,
        int FolderCount,
        int BookmarkCount);

    private sealed record NodeRow(
        bool IsFolder,
        long Id,
        long? ParentId,
        int Position,
        int ChildrenOrdinal,
        string PropsJson,
        string? RawJson,
        string? RootKey);
}

/// <summary>Supported root shapes of the file.</summary>
public static class RootKinds
{
    public const string Array = "array";
    public const string RootsObject = "roots-object";
    public const string Object = "object";
}
