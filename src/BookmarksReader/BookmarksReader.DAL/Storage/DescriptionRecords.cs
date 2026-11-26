namespace BookmarksReader.DAL.Storage;

/// <summary>A description row prepared for the administration grid.</summary>
public sealed record DescriptionRow(
    long Id,
    string Url,
    string Status,
    bool? IsSuccess,
    DateTimeOffset? ProcessedAt,
    int BookmarkCount,
    bool HasResult,
    bool HasErrors);

/// <summary>A description with its stored result and errors.</summary>
public sealed record DescriptionDetail(
    long Id,
    string Url,
    string Status,
    bool? IsSuccess,
    string? ResultJson,
    string? ErrorsJson,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ProcessedAt,
    int BookmarkCount);
