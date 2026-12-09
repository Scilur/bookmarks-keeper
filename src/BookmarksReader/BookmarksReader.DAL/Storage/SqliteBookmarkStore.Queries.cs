using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BookmarksReader.DAL.Storage;

/// <summary>Grid and edit queries used by the administration UI.</summary>
public sealed partial class SqliteBookmarkStore
{
    /// <summary>
    /// Bookmarks of one import, paged and optionally filtered by title or URL. When
    /// <paramref name="folderId"/> is given, only the bookmarks that sit directly in that folder.
    /// </summary>
    public PagedResult<BookmarkRow> GetBookmarks(
        long documentId,
        int page,
        int pageSize,
        string? search,
        long? folderId = null)
    {
        Initialize();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var pattern = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%";

        using var connection = OpenConnection();

        int total;
        using (var countCommand = connection.CreateCommand())
        {
            countCommand.CommandText = """
                SELECT COUNT(*)
                FROM bookmarks
                WHERE document_id = $document
                  AND ($folder IS NULL OR folder_id = $folder)
                  AND ($search IS NULL OR title LIKE $search OR url LIKE $search);
                """;
            countCommand.Parameters.AddWithValue("$document", documentId);
            countCommand.Parameters.AddWithValue("$folder", (object?)folderId ?? DBNull.Value);
            countCommand.Parameters.AddWithValue("$search", (object?)pattern ?? DBNull.Value);
            total = Convert.ToInt32(countCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT b.id, b.title, b.url, b.document_id, d.code, b.folder_id, f.title,
                   b.description_id, x.status, x.is_success, b.date_added
            FROM bookmarks b
            JOIN documents d ON d.id = b.document_id
            LEFT JOIN folders f ON f.id = b.folder_id
            LEFT JOIN descriptions x ON x.id = b.description_id
            WHERE b.document_id = $document
              AND ($folder IS NULL OR b.folder_id = $folder)
              AND ($search IS NULL OR b.title LIKE $search OR b.url LIKE $search)
            ORDER BY b.id
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$document", documentId);
        command.Parameters.AddWithValue("$folder", (object?)folderId ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", (object?)pattern ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", pageSize);
        command.Parameters.AddWithValue("$offset", (page - 1) * pageSize);

        var items = new List<BookmarkRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new BookmarkRow(
                Id: reader.GetInt64(0),
                Title: reader.IsDBNull(1) ? null : reader.GetString(1),
                Url: reader.IsDBNull(2) ? null : reader.GetString(2),
                DocumentId: reader.GetInt64(3),
                DocumentCode: reader.IsDBNull(4) ? null : reader.GetString(4),
                FolderId: reader.IsDBNull(5) ? null : reader.GetInt64(5),
                FolderTitle: reader.IsDBNull(6) ? null : reader.GetString(6),
                DescriptionId: reader.IsDBNull(7) ? null : reader.GetInt64(7),
                DescriptionStatus: reader.IsDBNull(8) ? null : reader.GetString(8),
                DescriptionIsSuccess: reader.IsDBNull(9) ? null : reader.GetInt64(9) == 1,
                DateAddedMilliseconds: reader.IsDBNull(10) ? null : reader.GetInt64(10),
                DescriptionResultJson: null,
                DescriptionErrorsJson: null,
                TranscriptStatus: null));
        }

        return new PagedResult<BookmarkRow>(items, total, page, pageSize);
    }

    /// <summary>One bookmark with the fields shown in the detail form.</summary>
    public BookmarkRow? GetBookmark(long bookmarkId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT b.id, b.title, b.url, b.document_id, d.code, b.folder_id, f.title,
                   b.description_id, x.status, x.is_success, b.date_added,
                   x.result_json, x.errors_json
            FROM bookmarks b
            JOIN documents d ON d.id = b.document_id
            LEFT JOIN folders f ON f.id = b.folder_id
            LEFT JOIN descriptions x ON x.id = b.description_id
            WHERE b.id = $id;
            """;
        command.Parameters.AddWithValue("$id", bookmarkId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new BookmarkRow(
            Id: reader.GetInt64(0),
            Title: reader.IsDBNull(1) ? null : reader.GetString(1),
            Url: reader.IsDBNull(2) ? null : reader.GetString(2),
            DocumentId: reader.GetInt64(3),
            DocumentCode: reader.IsDBNull(4) ? null : reader.GetString(4),
            FolderId: reader.IsDBNull(5) ? null : reader.GetInt64(5),
            FolderTitle: reader.IsDBNull(6) ? null : reader.GetString(6),
            DescriptionId: reader.IsDBNull(7) ? null : reader.GetInt64(7),
            DescriptionStatus: reader.IsDBNull(8) ? null : reader.GetString(8),
            DescriptionIsSuccess: reader.IsDBNull(9) ? null : reader.GetInt64(9) == 1,
            DateAddedMilliseconds: reader.IsDBNull(10) ? null : reader.GetInt64(10),
            DescriptionResultJson: reader.IsDBNull(11) ? null : reader.GetString(11),
            DescriptionErrorsJson: reader.IsDBNull(12) ? null : reader.GetString(12),
            TranscriptStatus: null);
    }

    /// <summary>Renames a bookmark; the URL is intentionally not editable.</summary>
    public bool UpdateBookmarkTitle(long bookmarkId, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var props = ReadProps(connection, transaction, "bookmarks", bookmarkId);
        if (props is null)
        {
            return false;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE bookmarks SET title = $title, props_json = $props WHERE id = $id;";
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$props", JsonProps.SetString(props, "title", title));
        command.Parameters.AddWithValue("$id", bookmarkId);
        var updated = command.ExecuteNonQuery() > 0;

        transaction.Commit();
        return updated;
    }

    /// <summary>Folders of one import, paged and optionally filtered by title.</summary>
    public PagedResult<FolderRow> GetFolders(long documentId, int page, int pageSize, string? search)
    {
        Initialize();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var pattern = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%";

        using var connection = OpenConnection();

        var total = CountRows(
            connection,
            """
            SELECT COUNT(*)
            FROM folders
            WHERE document_id = $document AND ($search IS NULL OR title LIKE $search);
            """,
            documentId,
            pattern);

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.id, f.title, f.document_id, d.code, f.parent_id, p.title, f.depth, f.position,
                   (SELECT COUNT(*) FROM folders c WHERE c.parent_id = f.id) +
                   (SELECT COUNT(*) FROM bookmarks b WHERE b.folder_id = f.id) AS child_count
            FROM folders f
            JOIN documents d ON d.id = f.document_id
            LEFT JOIN folders p ON p.id = f.parent_id
            WHERE f.document_id = $document
              AND ($search IS NULL OR f.title LIKE $search)
            ORDER BY f.id
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$document", documentId);
        command.Parameters.AddWithValue("$search", (object?)pattern ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", pageSize);
        command.Parameters.AddWithValue("$offset", (page - 1) * pageSize);

        var items = new List<FolderRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new FolderRow(
                Id: reader.GetInt64(0),
                Title: reader.IsDBNull(1) ? null : reader.GetString(1),
                DocumentId: reader.GetInt64(2),
                DocumentCode: reader.IsDBNull(3) ? null : reader.GetString(3),
                ParentId: reader.IsDBNull(4) ? null : reader.GetInt64(4),
                ParentTitle: reader.IsDBNull(5) ? null : reader.GetString(5),
                Depth: reader.GetInt32(6),
                Position: reader.GetInt32(7),
                ChildCount: reader.GetInt32(8)));
        }

        return new PagedResult<FolderRow>(items, total, page, pageSize);
    }

    /// <summary>
    /// Direct children of a folder (roots when <paramref name="parentId"/> is <see langword="null"/>),
    /// each with the number of its own child folders and its own links.
    /// </summary>
    public IReadOnlyList<FolderChildRow> GetFolderChildren(long documentId, long? parentId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.id, f.title, f.parent_id, f.depth, f.position,
                   (SELECT COUNT(*) FROM folders c WHERE c.parent_id = f.id) AS folder_count,
                   (SELECT COUNT(*) FROM bookmarks b WHERE b.folder_id = f.id) AS bookmark_count
            FROM folders f
            WHERE f.document_id = $document
              AND (($parent IS NULL AND f.parent_id IS NULL) OR f.parent_id = $parent)
            ORDER BY f.position, f.id;
            """;
        command.Parameters.AddWithValue("$document", documentId);
        command.Parameters.AddWithValue("$parent", (object?)parentId ?? DBNull.Value);

        var items = new List<FolderChildRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new FolderChildRow(
                Id: reader.GetInt64(0),
                Title: reader.IsDBNull(1) ? null : reader.GetString(1),
                ParentId: reader.IsDBNull(2) ? null : reader.GetInt64(2),
                Depth: reader.GetInt32(3),
                Position: reader.GetInt32(4),
                FolderCount: reader.GetInt32(5),
                BookmarkCount: reader.GetInt32(6)));
        }

        return items;
    }

    /// <summary>One folder with the fields shown in the detail form.</summary>
    public FolderRow? GetFolder(long folderId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT f.id, f.title, f.document_id, d.code, f.parent_id, p.title, f.depth, f.position,
                   (SELECT COUNT(*) FROM folders c WHERE c.parent_id = f.id) +
                   (SELECT COUNT(*) FROM bookmarks b WHERE b.folder_id = f.id) AS child_count
            FROM folders f
            JOIN documents d ON d.id = f.document_id
            LEFT JOIN folders p ON p.id = f.parent_id
            WHERE f.id = $id;
            """;
        command.Parameters.AddWithValue("$id", folderId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new FolderRow(
            Id: reader.GetInt64(0),
            Title: reader.IsDBNull(1) ? null : reader.GetString(1),
            DocumentId: reader.GetInt64(2),
            DocumentCode: reader.IsDBNull(3) ? null : reader.GetString(3),
            ParentId: reader.IsDBNull(4) ? null : reader.GetInt64(4),
            ParentTitle: reader.IsDBNull(5) ? null : reader.GetString(5),
            Depth: reader.GetInt32(6),
            Position: reader.GetInt32(7),
            ChildCount: reader.GetInt32(8));
    }

    /// <summary>Renames a folder, keeping the stored JSON in sync.</summary>
    public bool UpdateFolderTitle(long folderId, string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var props = ReadProps(connection, transaction, "folders", folderId);
        if (props is null)
        {
            return false;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE folders SET title = $title, props_json = $props WHERE id = $id;";
        command.Parameters.AddWithValue("$title", title);
        command.Parameters.AddWithValue("$props", JsonProps.SetString(props, "title", title));
        command.Parameters.AddWithValue("$id", folderId);
        var updated = command.ExecuteNonQuery() > 0;

        transaction.Commit();
        return updated;
    }

    private static int CountRows(SqliteConnection connection, string sql, long documentId, string? pattern)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("$document", documentId);
        command.Parameters.AddWithValue("$search", (object?)pattern ?? DBNull.Value);

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string? ReadProps(SqliteConnection connection, SqliteTransaction transaction, string table, long id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT props_json FROM {table} WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);

        var result = command.ExecuteScalar();
        return result is null or DBNull ? null : (string)result;
    }
}
