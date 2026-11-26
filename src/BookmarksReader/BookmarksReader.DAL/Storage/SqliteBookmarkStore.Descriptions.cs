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
            SELECT d.id, d.url, d.status, d.is_success, d.processed_at,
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
                Status: reader.GetString(2),
                IsSuccess: reader.IsDBNull(3) ? null : reader.GetInt64(3) == 1,
                ProcessedAt: ParseTimestamp(reader.IsDBNull(4) ? null : reader.GetString(4)),
                BookmarkCount: reader.GetInt32(5),
                HasResult: reader.GetInt32(6) == 1,
                HasErrors: reader.GetInt32(7) == 1));
        }

        return new PagedResult<DescriptionRow>(items, total, page, pageSize);
    }

    /// <summary>One description with the stored JSON result and error text.</summary>
    public DescriptionDetail? GetDescription(long descriptionId)
    {
        Initialize();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT d.id, d.url, d.status, d.is_success, d.result_json, d.errors_json,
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
            Status: reader.GetString(2),
            IsSuccess: reader.IsDBNull(3) ? null : reader.GetInt64(3) == 1,
            ResultJson: reader.IsDBNull(4) ? null : reader.GetString(4),
            ErrorsJson: reader.IsDBNull(5) ? null : reader.GetString(5),
            CreatedAt: ParseTimestamp(reader.GetString(6))!.Value,
            ProcessedAt: ParseTimestamp(reader.IsDBNull(7) ? null : reader.GetString(7)),
            BookmarkCount: reader.GetInt32(8));
    }

    private static DateTimeOffset? ParseTimestamp(string? value) =>
        value is null
            ? null
            : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
