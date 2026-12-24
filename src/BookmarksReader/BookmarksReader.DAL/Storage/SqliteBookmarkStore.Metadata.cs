using System.Globalization;
using System.Text.Json;
using BookmarksReader.DAL.Bookmarks;
using Microsoft.Data.Sqlite;

namespace BookmarksReader.DAL.Storage;

/// <summary>How the rows of one kind were merged while importing a metadata document.</summary>
/// <param name="Inserted">Rows that did not exist and were added.</param>
/// <param name="Updated">Rows that existed with an older timestamp and were replaced.</param>
/// <param name="Skipped">Rows that existed with an equal or newer timestamp and were kept.</param>
public sealed record MetadataImportCounts(int Inserted, int Updated, int Skipped);

/// <summary>Outcome of importing a metadata document.</summary>
/// <param name="Descriptions">Merge counters of the descriptions.</param>
/// <param name="Transcripts">Merge counters of the transcripts.</param>
public sealed record MetadataImportResult(MetadataImportCounts Descriptions, MetadataImportCounts Transcripts);

/// <summary>
/// Descriptions and transcripts as a portable JSON document: the payload of the
/// <c>Export / import meta data</c> card. Descriptions are keyed by URL, transcripts by video id,
/// and every entry carries the moment it was collected, so a later copy always wins on import.
/// </summary>
public sealed partial class SqliteBookmarkStore
{
    /// <summary>Marker written to every metadata document.</summary>
    public const string MetadataFormat = "bookmarks-reader-metadata";

    /// <summary>Version of the metadata layout written by <see cref="ExportMetadata"/>.</summary>
    public const int MetadataFormatVersion = 1;

    private const int TranscriptIdBatchSize = 400;

    /// <summary>
    /// Writes the collected descriptions and transcripts of one import, or of every import when
    /// <paramref name="documentId"/> is <see langword="null"/>, as a metadata document.
    /// Only rows that carry a collection time are exported: they are the ones with a real payload.
    /// </summary>
    /// <param name="documentId">Import to export, or <see langword="null"/> for the whole database.</param>
    /// <param name="code">Code of that import, written into the document for reference.</param>
    /// <param name="part">Which part to write; <see cref="MetadataPart.All"/> writes both.</param>
    /// <param name="destination">Stream that receives the JSON.</param>
    public void ExportMetadata(long? documentId, string? code, MetadataPart part, Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        Initialize();

        using var connection = OpenConnection();
        var descriptions = part == MetadataPart.Transcripts
            ? []
            : ReadMetadataDescriptions(connection, documentId);
        var transcripts = part == MetadataPart.Descriptions
            ? []
            : ReadMetadataTranscripts(connection, documentId);

        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions
        {
            Indented = true,
            SkipValidation = true,
        });

        writer.WriteStartObject();
        writer.WriteString("format", MetadataFormat);
        writer.WriteNumber("formatVersion", MetadataFormatVersion);
        writer.WriteString("exportedAt", FormatTimestamp(DateTimeOffset.UtcNow));

        writer.WritePropertyName("scope");
        writer.WriteStartObject();
        writer.WriteString("kind", documentId is null ? "all" : "import");
        writer.WriteString("part", part switch
        {
            MetadataPart.Descriptions => "descriptions",
            MetadataPart.Transcripts => "transcripts",
            _ => "all",
        });

        if (code is not null)
        {
            writer.WriteString("code", code);
        }

        writer.WriteEndObject();

        if (part != MetadataPart.Transcripts)
        {
            writer.WritePropertyName("descriptions");
            writer.WriteStartObject();

            foreach (var description in descriptions)
            {
                writer.WritePropertyName(description.Url);
                WriteMetadataDescription(writer, description);
            }

            writer.WriteEndObject();
        }

        if (part != MetadataPart.Descriptions)
        {
            writer.WritePropertyName("transcripts");
            writer.WriteStartObject();

            foreach (var transcript in transcripts)
            {
                writer.WritePropertyName(transcript.VideoId);
                WriteMetadataTranscript(writer, transcript);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.Flush();
    }

    /// <summary>
    /// Merges a metadata document written by <see cref="ExportMetadata"/> into the database.
    /// A row that is already stored is replaced only when the imported copy was collected later;
    /// rows without a stored timestamp accept the imported one. Descriptions left without a
    /// bookmark link are attached to the bookmarks that point to the same URL.
    /// </summary>
    /// <param name="source">Stream with the JSON document.</param>
    /// <param name="part">Which part to apply; <see cref="MetadataPart.All"/> applies both.</param>
    /// <exception cref="InvalidDataException">The document is not a metadata object with entries.</exception>
    /// <exception cref="JsonException">The stream does not contain valid JSON.</exception>
    public MetadataImportResult ImportMetadata(Stream source, MetadataPart part)
    {
        ArgumentNullException.ThrowIfNull(source);

        using var document = JsonDocument.Parse(source, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip,
        });

        var root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("The metadata file must contain a JSON object.");
        }

        var descriptions = part == MetadataPart.Transcripts
            ? []
            : ReadImportedDescriptions(root);
        var transcripts = part == MetadataPart.Descriptions
            ? []
            : ReadImportedTranscripts(root);

        if (part == MetadataPart.Descriptions && descriptions.Count == 0)
        {
            throw new InvalidDataException(
                "The file contains no descriptions; expected a \"descriptions\" object keyed by URL.");
        }

        if (part == MetadataPart.Transcripts && transcripts.Count == 0)
        {
            throw new InvalidDataException(
                "The file contains no transcripts; expected a \"transcripts\" object keyed by video id.");
        }

        if (part == MetadataPart.All && descriptions.Count == 0 && transcripts.Count == 0)
        {
            throw new InvalidDataException(
                "The file contains neither descriptions nor transcripts; expected \"descriptions\" and \"transcripts\" objects.");
        }

        Initialize();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        var descriptionCounts = MergeDescriptions(connection, transaction, descriptions);
        var transcriptCounts = MergeTranscripts(connection, transaction, transcripts);

        RebuildCollectionChildren(connection, transaction);
        LinkBookmarksToDescriptions(connection, transaction);

        transaction.Commit();

        return new MetadataImportResult(descriptionCounts, transcriptCounts);
    }

    private static MetadataImportCounts MergeDescriptions(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ImportedMetadataDescription> descriptions)
    {
        var inserted = 0;
        var updated = 0;
        var skipped = 0;

        if (descriptions.Count == 0)
        {
            return new MetadataImportCounts(0, 0, 0);
        }

        using var findCommand = connection.CreateCommand();
        findCommand.Transaction = transaction;
        findCommand.CommandText = """
            SELECT id, processed_at
            FROM descriptions
            WHERE url = $url
            ORDER BY IFNULL(processed_at, '') DESC, id DESC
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

            if (existingId is null)
            {
                insertCommand.Parameters["$url"].Value = description.Url;
                insertCommand.Parameters["$video"].Value = description.VideoId;
                insertCommand.Parameters["$status"].Value = description.Status;
                insertCommand.Parameters["$result"].Value = (object?)description.ResultJson ?? DBNull.Value;
                insertCommand.Parameters["$success"].Value = description.IsSuccess is { } success
                    ? (success ? 1 : 0)
                    : DBNull.Value;
                insertCommand.Parameters["$errors"].Value = (object?)description.ErrorsJson ?? DBNull.Value;
                insertCommand.Parameters["$created"].Value = FormatTimestamp(
                    description.CreatedAt ?? description.ProcessedAt ?? DateTimeOffset.UtcNow);
                insertCommand.Parameters["$processed"].Value = description.ProcessedAt is { } imported
                    ? FormatTimestamp(imported)
                    : DBNull.Value;
                insertCommand.ExecuteNonQuery();
                inserted++;
                continue;
            }

            // The later copy wins. Without an imported timestamp the stored row is the reference.
            if (description.ProcessedAt is not { } incoming ||
                (existingProcessedAt is { } current && incoming <= current))
            {
                skipped++;
                continue;
            }

            updateCommand.Parameters["$status"].Value = description.Status;
            updateCommand.Parameters["$result"].Value = (object?)description.ResultJson ?? DBNull.Value;
            updateCommand.Parameters["$success"].Value = description.IsSuccess is { } importedSuccess
                ? (importedSuccess ? 1 : 0)
                : DBNull.Value;
            updateCommand.Parameters["$errors"].Value = (object?)description.ErrorsJson ?? DBNull.Value;
            updateCommand.Parameters["$processed"].Value = FormatTimestamp(incoming);
            updateCommand.Parameters["$id"].Value = existingId.Value;
            updateCommand.ExecuteNonQuery();
            updated++;
        }

        return new MetadataImportCounts(inserted, updated, skipped);
    }

    private static MetadataImportCounts MergeTranscripts(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ImportedMetadataTranscript> transcripts)
    {
        var inserted = 0;
        var updated = 0;
        var skipped = 0;

        if (transcripts.Count == 0)
        {
            return new MetadataImportCounts(0, 0, 0);
        }

        using var findCommand = connection.CreateCommand();
        findCommand.Transaction = transaction;
        findCommand.CommandText = "SELECT id, captured_at FROM transcripts WHERE video_id = $videoId;";
        var videoParameter = findCommand.Parameters.Add("$videoId", SqliteType.Text);

        using var insertCommand = connection.CreateCommand();
        insertCommand.Transaction = transaction;
        insertCommand.CommandText = """
            INSERT INTO transcripts
                (video_id, url, language, is_auto_generated, text, segments_json, captured_at, received_at, status)
            VALUES
                ($videoId, $url, $language, $auto, $text, $segments, $captured, $received, $status);
            """;
        insertCommand.Parameters.Add("$videoId", SqliteType.Text);
        insertCommand.Parameters.Add("$url", SqliteType.Text);
        insertCommand.Parameters.Add("$language", SqliteType.Text);
        insertCommand.Parameters.Add("$auto", SqliteType.Integer);
        insertCommand.Parameters.Add("$text", SqliteType.Text);
        insertCommand.Parameters.Add("$segments", SqliteType.Text);
        insertCommand.Parameters.Add("$captured", SqliteType.Text);
        insertCommand.Parameters.Add("$received", SqliteType.Text);
        insertCommand.Parameters.Add("$status", SqliteType.Text);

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
        updateCommand.Parameters.Add("$url", SqliteType.Text);
        updateCommand.Parameters.Add("$language", SqliteType.Text);
        updateCommand.Parameters.Add("$auto", SqliteType.Integer);
        updateCommand.Parameters.Add("$text", SqliteType.Text);
        updateCommand.Parameters.Add("$segments", SqliteType.Text);
        updateCommand.Parameters.Add("$captured", SqliteType.Text);
        updateCommand.Parameters.Add("$received", SqliteType.Text);
        updateCommand.Parameters.Add("$status", SqliteType.Text);
        updateCommand.Parameters.Add("$id", SqliteType.Integer);

        var receivedAt = FormatTimestamp(DateTimeOffset.UtcNow);

        foreach (var transcript in transcripts)
        {
            videoParameter.Value = transcript.VideoId;

            long? existingId = null;
            DateTimeOffset? existingCapturedAt = null;

            using (var reader = findCommand.ExecuteReader())
            {
                if (reader.Read())
                {
                    existingId = reader.GetInt64(0);
                    existingCapturedAt = ParseTimestamp(reader.GetString(1));
                }
            }

            if (existingId is null)
            {
                insertCommand.Parameters["$videoId"].Value = transcript.VideoId;
                insertCommand.Parameters["$url"].Value = transcript.Url;
                insertCommand.Parameters["$language"].Value = (object?)transcript.Language ?? DBNull.Value;
                insertCommand.Parameters["$auto"].Value = transcript.IsAutoGenerated is { } isAuto
                    ? (isAuto ? 1 : 0)
                    : DBNull.Value;
                insertCommand.Parameters["$text"].Value = transcript.Text;
                insertCommand.Parameters["$segments"].Value = (object?)transcript.SegmentsJson ?? DBNull.Value;
                insertCommand.Parameters["$captured"].Value = FormatTimestamp(transcript.CapturedAt);
                insertCommand.Parameters["$received"].Value = receivedAt;
                insertCommand.Parameters["$status"].Value = transcript.Status;
                insertCommand.ExecuteNonQuery();
                inserted++;
                continue;
            }

            if (existingCapturedAt is { } current && transcript.CapturedAt <= current)
            {
                skipped++;
                continue;
            }

            updateCommand.Parameters["$url"].Value = transcript.Url;
            updateCommand.Parameters["$language"].Value = (object?)transcript.Language ?? DBNull.Value;
            updateCommand.Parameters["$auto"].Value = transcript.IsAutoGenerated is { } importedAuto
                ? (importedAuto ? 1 : 0)
                : DBNull.Value;
            updateCommand.Parameters["$text"].Value = transcript.Text;
            updateCommand.Parameters["$segments"].Value = (object?)transcript.SegmentsJson ?? DBNull.Value;
            updateCommand.Parameters["$captured"].Value = FormatTimestamp(transcript.CapturedAt);
            updateCommand.Parameters["$received"].Value = receivedAt;
            updateCommand.Parameters["$status"].Value = transcript.Status;
            updateCommand.Parameters["$id"].Value = existingId.Value;
            updateCommand.ExecuteNonQuery();
            updated++;
        }

        return new MetadataImportCounts(inserted, updated, skipped);
    }

    /// <summary>Attaches stored descriptions to bookmarks that still have no link to one.</summary>
    private static void LinkBookmarksToDescriptions(SqliteConnection connection, SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE bookmarks
            SET description_id = (
                SELECT d.id
                FROM descriptions d
                WHERE d.url = bookmarks.url
                ORDER BY (d.status = $processed AND IFNULL(d.is_success, 0) = 1) DESC,
                         IFNULL(d.processed_at, '') DESC,
                         d.id DESC
                LIMIT 1)
            WHERE description_id IS NULL
              AND EXISTS (SELECT 1 FROM descriptions d WHERE d.url = bookmarks.url);
            """;
        command.Parameters.AddWithValue("$processed", DescriptionStatus.Processed);
        command.ExecuteNonQuery();
    }

    private static List<MetadataDescriptionRow> ReadMetadataDescriptions(SqliteConnection connection, long? documentId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = documentId is null
            ? """
              SELECT url, video_id, status, is_success, result_json, errors_json, created_at, processed_at
              FROM (
                  SELECT d.id, d.url, d.video_id, d.status, d.is_success, d.result_json, d.errors_json,
                         d.created_at, d.processed_at,
                         ROW_NUMBER() OVER (
                             PARTITION BY d.url
                             ORDER BY IFNULL(d.processed_at, '') DESC, d.id DESC) AS rn
                  FROM descriptions d
                  WHERE d.processed_at IS NOT NULL
                    AND d.parent_description_id IS NULL)
              WHERE rn = 1
              ORDER BY url;
              """
            : """
              SELECT url, video_id, status, is_success, result_json, errors_json, created_at, processed_at
              FROM (
                  SELECT d.id, d.url, d.video_id, d.status, d.is_success, d.result_json, d.errors_json,
                         d.created_at, d.processed_at,
                         ROW_NUMBER() OVER (
                             PARTITION BY d.url
                             ORDER BY IFNULL(d.processed_at, '') DESC, d.id DESC) AS rn
                  FROM descriptions d
                  WHERE d.processed_at IS NOT NULL
                    AND d.parent_description_id IS NULL
                    AND EXISTS (
                        SELECT 1 FROM bookmarks b
                        WHERE b.document_id = $document AND b.url = d.url))
              WHERE rn = 1
              ORDER BY url;
              """;

        if (documentId is { } id)
        {
            command.Parameters.AddWithValue("$document", id);
        }

        var items = new List<MetadataDescriptionRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new MetadataDescriptionRow(
                Url: reader.GetString(0),
                VideoId: reader.IsDBNull(1) ? null : reader.GetString(1),
                Status: reader.GetString(2),
                IsSuccess: reader.IsDBNull(3) ? null : reader.GetInt64(3) == 1,
                ResultJson: reader.IsDBNull(4) ? null : reader.GetString(4),
                ErrorsJson: reader.IsDBNull(5) ? null : reader.GetString(5),
                CreatedAt: ParseTimestamp(reader.GetString(6)),
                ProcessedAt: reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7))));
        }

        return items;
    }

    private static List<MetadataTranscriptRow> ReadMetadataTranscripts(SqliteConnection connection, long? documentId)
    {
        if (documentId is { } id)
        {
            var videoIds = ReadDocumentVideoIds(connection, id);

            if (videoIds.Count == 0)
            {
                return [];
            }

            var selected = new List<MetadataTranscriptRow>();

            foreach (var batch in Batch(videoIds, TranscriptIdBatchSize))
            {
                selected.AddRange(ReadMetadataTranscripts(connection, batch));
            }

            return selected.OrderBy(item => item.VideoId, StringComparer.Ordinal).ToList();
        }

        return ReadMetadataTranscripts(connection, videoIds: null);
    }

    private static List<MetadataTranscriptRow> ReadMetadataTranscripts(
        SqliteConnection connection,
        IReadOnlyList<string>? videoIds)
    {
        using var command = connection.CreateCommand();

        const string select = """
            SELECT video_id, url, language, is_auto_generated, text, segments_json, captured_at, status
            FROM transcripts
            """;

        if (videoIds is null)
        {
            command.CommandText = select + " ORDER BY video_id;";
        }
        else
        {
            var names = new List<string>(videoIds.Count);

            for (var index = 0; index < videoIds.Count; index++)
            {
                var name = "$v" + index.ToString(CultureInfo.InvariantCulture);
                names.Add(name);
                command.Parameters.AddWithValue(name, videoIds[index]);
            }

            command.CommandText = select + $" WHERE video_id IN ({string.Join(", ", names)}) ORDER BY video_id;";
        }

        var items = new List<MetadataTranscriptRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new MetadataTranscriptRow(
                VideoId: reader.GetString(0),
                Url: reader.GetString(1),
                Language: reader.IsDBNull(2) ? null : reader.GetString(2),
                IsAutoGenerated: reader.IsDBNull(3) ? null : reader.GetInt64(3) == 1,
                Text: reader.GetString(4),
                SegmentsJson: reader.IsDBNull(5) ? null : reader.GetString(5),
                CapturedAt: ParseTimestamp(reader.GetString(6)) ?? DateTimeOffset.UtcNow,
                Status: reader.IsDBNull(7) ? TranscriptStatus.Collected : reader.GetString(7)));
        }

        return items;
    }

    /// <summary>YouTube video identifiers referenced by the bookmarks of one import.</summary>
    private static List<string> ReadDocumentVideoIds(SqliteConnection connection, long documentId)
    {
        var videoIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT DISTINCT d.video_id
                FROM descriptions d
                WHERE d.video_id IS NOT NULL
                  AND d.video_id <> ''
                  AND EXISTS (
                      SELECT 1 FROM bookmarks b
                      WHERE b.document_id = $document
                        AND (b.url = d.url
                             OR (d.parent_description_id IS NOT NULL
                                 AND b.description_id = d.parent_description_id)));
                """;
            command.Parameters.AddWithValue("$document", documentId);

            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                var videoId = reader.GetString(0);
                if (seen.Add(videoId))
                {
                    videoIds.Add(videoId);
                }
            }
        }

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT DISTINCT url
                FROM bookmarks
                WHERE document_id = $document AND url IS NOT NULL AND url <> '';
                """;
            command.Parameters.AddWithValue("$document", documentId);

            using var reader = command.ExecuteReader();

            while (reader.Read())
            {
                if (YoutubeUrlParser.TryGetVideoId(reader.GetString(0), out var videoId) && seen.Add(videoId))
                {
                    videoIds.Add(videoId);
                }
            }
        }

        return videoIds;
    }

    /// <summary>
    /// Recreates the child descriptions of collection descriptions after a metadata import: the
    /// exported parent document carries the whole video list, so the per-video rows can be
    /// rebuilt from it even though only the parent is stored in the export.
    /// </summary>
    private static void RebuildCollectionChildren(SqliteConnection connection, SqliteTransaction transaction)
    {
        var parents = new List<(long Id, string ResultJson, string ProcessedAt)>();

        using (var selectCommand = connection.CreateCommand())
        {
            selectCommand.Transaction = transaction;
            selectCommand.CommandText = """
                SELECT id, result_json, processed_at
                FROM descriptions
                WHERE parent_description_id IS NULL
                  AND processed_at IS NOT NULL
                  AND result_json IS NOT NULL
                  AND result_json LIKE '%"videos"%';
                """;

            using var reader = selectCommand.ExecuteReader();
            while (reader.Read())
            {
                parents.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
            }
        }

        if (parents.Count == 0)
        {
            return;
        }

        using var deleteCommand = connection.CreateCommand();
        deleteCommand.Transaction = transaction;
        deleteCommand.CommandText = "DELETE FROM descriptions WHERE parent_description_id = $parent;";
        deleteCommand.Parameters.Add("$parent", SqliteType.Integer);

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
        insertCommand.Parameters.Add("$parent", SqliteType.Integer);
        insertCommand.Parameters.Add("$position", SqliteType.Integer);
        insertCommand.Parameters.Add("$processed", SqliteType.Text);
        insertCommand.Parameters.Add("$result", SqliteType.Text);
        insertCommand.Parameters.Add("$created", SqliteType.Text);
        insertCommand.Parameters.Add("$processedAt", SqliteType.Text);
        insertCommand.Parameters["$processed"].Value = DescriptionStatus.Processed;

        foreach (var parent in parents)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(parent.ResultJson);
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("kind", out var kind) ||
                    kind.ValueKind != JsonValueKind.String ||
                    kind.GetString() is not ("playlist" or "channel") ||
                    !root.TryGetProperty("videos", out var videos) ||
                    videos.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                deleteCommand.Parameters["$parent"].Value = parent.Id;
                deleteCommand.ExecuteNonQuery();

                var position = 0;
                foreach (var video in videos.EnumerateArray())
                {
                    if (video.ValueKind != JsonValueKind.Object ||
                        !video.TryGetProperty("videoId", out var videoIdElement) ||
                        videoIdElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var videoId = videoIdElement.GetString();
                    if (!YoutubeUrlParser.IsValidVideoId(videoId))
                    {
                        continue;
                    }

                    insertCommand.Parameters["$url"].Value = YoutubeUrlParser.BuildWatchUrl(videoId!);
                    insertCommand.Parameters["$video"].Value = videoId!;
                    insertCommand.Parameters["$parent"].Value = parent.Id;
                    insertCommand.Parameters["$position"].Value = position;
                    insertCommand.Parameters["$result"].Value = video.GetRawText();
                    insertCommand.Parameters["$created"].Value = parent.ProcessedAt;
                    insertCommand.Parameters["$processedAt"].Value = parent.ProcessedAt;
                    insertCommand.ExecuteNonQuery();
                    position++;
                }
            }
        }
    }

    private static IEnumerable<List<string>> Batch(List<string> values, int size)
    {
        for (var index = 0; index < values.Count; index += size)
        {
            yield return values.GetRange(index, Math.Min(size, values.Count - index));
        }
    }

    private static void WriteMetadataDescription(Utf8JsonWriter writer, MetadataDescriptionRow description)
    {
        writer.WriteStartObject();
        writer.WriteString("status", description.Status);

        if (!string.IsNullOrEmpty(description.VideoId))
        {
            writer.WriteString("videoId", description.VideoId);
        }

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

    private static void WriteMetadataTranscript(Utf8JsonWriter writer, MetadataTranscriptRow transcript)
    {
        writer.WriteStartObject();
        writer.WriteString("url", transcript.Url);
        writer.WriteString("capturedAt", FormatTimestamp(transcript.CapturedAt));

        if (!string.IsNullOrEmpty(transcript.Language))
        {
            writer.WriteString("language", transcript.Language);
        }

        if (transcript.IsAutoGenerated is { } isAutoGenerated)
        {
            writer.WriteBoolean("isAutoGenerated", isAutoGenerated);
        }

        writer.WriteString("text", transcript.Text);
        WriteJsonValue(writer, "segments", transcript.SegmentsJson);

        if (!string.Equals(transcript.Status, TranscriptStatus.Collected, StringComparison.Ordinal))
        {
            writer.WriteString("status", transcript.Status);
        }

        writer.WriteEndObject();
    }

    private static List<ImportedMetadataDescription> ReadImportedDescriptions(JsonElement root)
    {
        var items = new List<ImportedMetadataDescription>();

        if (!root.TryGetProperty("descriptions", out var descriptions) ||
            descriptions.ValueKind != JsonValueKind.Object)
        {
            return items;
        }

        foreach (var property in descriptions.EnumerateObject())
        {
            var url = property.Name.Trim();

            if (url.Length == 0 || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var entry = property.Value;
            var videoId = ReadString(entry, "videoId");

            if (string.IsNullOrEmpty(videoId))
            {
                videoId = YoutubeUrlParser.TryGetVideoId(url, out var parsed) ? parsed : string.Empty;
            }

            items.Add(new ImportedMetadataDescription(
                Url: url,
                VideoId: videoId,
                Status: ReadString(entry, "status") is { Length: > 0 } status ? status : DescriptionStatus.Processed,
                IsSuccess: ReadBoolean(entry, "isSuccess"),
                ResultJson: ReadJsonText(entry, "result"),
                ErrorsJson: ReadJsonText(entry, "errors"),
                CreatedAt: ReadTimestamp(entry, "createdAt"),
                ProcessedAt: ReadTimestamp(entry, "processedAt")));
        }

        return items;
    }

    private static List<ImportedMetadataTranscript> ReadImportedTranscripts(JsonElement root)
    {
        var items = new List<ImportedMetadataTranscript>();

        if (!root.TryGetProperty("transcripts", out var transcripts) ||
            transcripts.ValueKind != JsonValueKind.Object)
        {
            return items;
        }

        foreach (var property in transcripts.EnumerateObject())
        {
            var videoId = property.Name.Trim();

            if (videoId.Length == 0 || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var entry = property.Value;
            var text = ReadString(entry, "text");

            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            var url = ReadString(entry, "url");
            var status = ReadString(entry, "status");

            if (string.IsNullOrWhiteSpace(status))
            {
                // Files written before the status column existed mark failures with a text prefix.
                status = text.StartsWith(TranscriptStatus.ErrorPrefix, StringComparison.Ordinal)
                    ? TranscriptStatus.Unavailable
                    : TranscriptStatus.Collected;
            }

            items.Add(new ImportedMetadataTranscript(
                VideoId: videoId,
                Url: string.IsNullOrWhiteSpace(url) ? $"https://www.youtube.com/watch?v={videoId}" : url,
                Language: ReadString(entry, "language"),
                IsAutoGenerated: ReadBoolean(entry, "isAutoGenerated"),
                Text: text,
                SegmentsJson: ReadJsonText(entry, "segments"),
                CapturedAt: ReadTimestamp(entry, "capturedAt") ?? DateTimeOffset.UtcNow,
                Status: status));
        }

        return items;
    }

    /// <summary>
    /// Reads a property as the text stored in the database. A JSON string is unwrapped, which keeps
    /// plain error messages readable and mirrors the import of a full bookmarks export.
    /// </summary>
    private static string? ReadJsonText(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => value.GetString(),
            _ => value.GetRawText(),
        };
    }

    private static string? ReadString(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool? ReadBoolean(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static DateTimeOffset? ReadTimestamp(JsonElement entry, string name)
    {
        if (!entry.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(
                value.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private sealed record MetadataDescriptionRow(
        string Url,
        string? VideoId,
        string Status,
        bool? IsSuccess,
        string? ResultJson,
        string? ErrorsJson,
        DateTimeOffset? CreatedAt,
        DateTimeOffset? ProcessedAt);

    private sealed record MetadataTranscriptRow(
        string VideoId,
        string Url,
        string? Language,
        bool? IsAutoGenerated,
        string Text,
        string? SegmentsJson,
        DateTimeOffset CapturedAt,
        string Status);

    private sealed record ImportedMetadataDescription(
        string Url,
        string VideoId,
        string Status,
        bool? IsSuccess,
        string? ResultJson,
        string? ErrorsJson,
        DateTimeOffset? CreatedAt,
        DateTimeOffset? ProcessedAt);

    private sealed record ImportedMetadataTranscript(
        string VideoId,
        string Url,
        string? Language,
        bool? IsAutoGenerated,
        string Text,
        string? SegmentsJson,
        DateTimeOffset CapturedAt,
        string Status);
}
