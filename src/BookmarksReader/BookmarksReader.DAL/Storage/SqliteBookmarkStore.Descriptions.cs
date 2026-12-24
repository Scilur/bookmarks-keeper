using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BookmarksReader.DAL.Storage;

/// <summary>Description grid and detail queries used by the administration UI.</summary>
public sealed partial class SqliteBookmarkStore
{
    /// <summary>Descriptions linked to the bookmarks of one import, paged and filtered.</summary>
    public PagedResult<DescriptionRow> GetDescriptions(
        long documentId,
        int page,
        int pageSize,
        string? search,
        string? status)
    {
        Initialize();

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        var pattern = string.IsNullOrWhiteSpace(search) ? null : $"%{search.Trim()}%";
        var statusFilter = string.IsNullOrWhiteSpace(status) ? null : status.Trim();

        using var connection = OpenConnection();

        int total;
        using (var countCommand = connection.CreateCommand())
        {
            countCommand.CommandText = """
                SELECT COUNT(*)
                FROM descriptions d
                WHERE EXISTS (SELECT 1 FROM bookmarks b WHERE b.document_id = $document AND b.url = d.url)
                  AND ($status IS NULL OR d.status = $status)
                  AND ($search IS NULL OR d.url LIKE $search);
                """;
            countCommand.Parameters.AddWithValue("$document", documentId);
            countCommand.Parameters.AddWithValue("$status", (object?)statusFilter ?? DBNull.Value);
            countCommand.Parameters.AddWithValue("$search", (object?)pattern ?? DBNull.Value);
            total = Convert.ToInt32(countCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.url, d.video_id, d.status, d.is_success, d.processed_at,
                   (SELECT COUNT(*) FROM bookmarks b WHERE b.document_id = $document AND b.url = d.url) AS bookmark_count,
                   d.result_json IS NOT NULL AS has_result,
                   d.errors_json IS NOT NULL AS has_errors
            FROM descriptions d
            WHERE EXISTS (SELECT 1 FROM bookmarks b WHERE b.document_id = $document AND b.url = d.url)
              AND ($status IS NULL OR d.status = $status)
              AND ($search IS NULL OR d.url LIKE $search)
            ORDER BY d.id DESC
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$document", documentId);
        command.Parameters.AddWithValue("$status", (object?)statusFilter ?? DBNull.Value);
        command.Parameters.AddWithValue("$search", (object?)pattern ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", pageSize);
        command.Parameters.AddWithValue("$offset", (page - 1) * pageSize);

        var items = new List<DescriptionRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new DescriptionRow(
                Id: reader.GetInt64(0),
                Url: reader.GetString(1),
                VideoId: reader.IsDBNull(2) ? null : reader.GetString(2),
                Status: reader.GetString(3),
                IsSuccess: reader.IsDBNull(4) ? null : reader.GetInt64(4) == 1,
                ProcessedAt: ParseTimestamp(reader.IsDBNull(5) ? null : reader.GetString(5)),
                BookmarkCount: reader.GetInt32(6),
                HasResult: reader.GetInt32(7) == 1,
                HasErrors: reader.GetInt32(8) == 1));
        }

        return new PagedResult<DescriptionRow>(items, total, page, pageSize);
    }

    /// <summary>
    /// First description for each YouTube video without a transcript, optionally restricted to an import code.
    /// </summary>
    public IReadOnlyList<DescriptionWithoutTranscriptRow> GetDescriptionsWithoutTranscript(int take, string importCode)
    {
        Initialize();

        take = Math.Clamp(take, 1, 1000);

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            WITH candidate_ids AS (
                SELECT MIN(d.id) AS id
                FROM descriptions d
                WHERE d.video_id IS NOT NULL
                  AND d.video_id <> ''
                  AND (
                    $importCode = 'ALL'
                    OR EXISTS (
                        SELECT 1
                        FROM bookmarks b
                        JOIN documents doc ON doc.id = b.document_id
                        WHERE doc.code = $importCode
                          AND (b.url = d.url
                               OR (d.parent_description_id IS NOT NULL
                                   AND b.description_id = d.parent_description_id))
                    )
                  )
                  AND NOT EXISTS (SELECT 1 FROM transcripts t WHERE t.video_id = d.video_id)
                GROUP BY d.video_id
                ORDER BY MIN(d.id)
                LIMIT $take
            )
            SELECT d.id, d.url, d.video_id, d.status, d.is_success, d.processed_at
            FROM candidate_ids c
            JOIN descriptions d ON d.id = c.id
            ORDER BY d.id;
            """;
        command.Parameters.AddWithValue("$take", take);
        command.Parameters.AddWithValue("$importCode", importCode);

        var items = new List<DescriptionWithoutTranscriptRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new DescriptionWithoutTranscriptRow(
                Id: reader.GetInt64(0),
                Url: reader.GetString(1),
                VideoId: reader.GetString(2),
                Status: reader.GetString(3),
                IsSuccess: reader.IsDBNull(4) ? null : reader.GetInt64(4) == 1,
                ProcessedAt: reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5))));
        }

        return items;
    }

    /// <summary>
    /// Videos stored as child descriptions of a collection description, in display order, with
    /// the transcript status of each video.
    /// </summary>
    public IReadOnlyList<DescriptionVideoRow> GetDescriptionChildren(long descriptionId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.url, d.video_id, d.position, d.result_json, t.status
            FROM descriptions d
            LEFT JOIN transcripts t ON t.video_id = d.video_id
            WHERE d.parent_description_id = $parent
            ORDER BY d.position, d.id;
            """;
        command.Parameters.AddWithValue("$parent", descriptionId);

        var items = new List<DescriptionVideoRow>();
        using var reader = command.ExecuteReader();

        while (reader.Read())
        {
            items.Add(new DescriptionVideoRow(
                Id: reader.GetInt64(0),
                Url: reader.GetString(1),
                VideoId: reader.IsDBNull(2) ? null : reader.GetString(2),
                Position: reader.GetInt32(3),
                ResultJson: reader.IsDBNull(4) ? null : reader.GetString(4),
                TranscriptStatus: reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return items;
    }

    /// <summary>One description with the stored JSON result and error text.</summary>
    public DescriptionDetail? GetDescription(long descriptionId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.url, d.video_id, d.status, d.is_success, d.result_json, d.errors_json,
                   d.created_at, d.processed_at,
                   (SELECT COUNT(*) FROM bookmarks b WHERE b.description_id = d.id) AS bookmark_count
            FROM descriptions d
            WHERE d.id = $id;
            """;
        command.Parameters.AddWithValue("$id", descriptionId);

        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new DescriptionDetail(
            Id: reader.GetInt64(0),
            Url: reader.GetString(1),
            VideoId: reader.IsDBNull(2) ? null : reader.GetString(2),
            Status: reader.GetString(3),
            IsSuccess: reader.IsDBNull(4) ? null : reader.GetInt64(4) == 1,
            ResultJson: reader.IsDBNull(5) ? null : reader.GetString(5),
            ErrorsJson: reader.IsDBNull(6) ? null : reader.GetString(6),
            CreatedAt: ParseTimestamp(reader.GetString(7))!.Value,
            ProcessedAt: ParseTimestamp(reader.IsDBNull(8) ? null : reader.GetString(8)),
            BookmarkCount: reader.GetInt32(9));
    }

    private static DateTimeOffset? ParseTimestamp(string? value) =>
        value is null
            ? null
            : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
