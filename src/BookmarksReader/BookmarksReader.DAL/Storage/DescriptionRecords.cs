namespace BookmarksReader.DAL.Storage;

/// <summary>A description row prepared for the administration grid.</summary>
public sealed record DescriptionRow(
    long Id,
    string Url,
    string? VideoId,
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
    string? VideoId,
    string Status,
    bool? IsSuccess,
    string? ResultJson,
    string? ErrorsJson,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ProcessedAt,
    int BookmarkCount);
/// <summary>A description whose YouTube video has no transcript yet.</summary>
public sealed record DescriptionWithoutTranscriptRow(
    long Id,
    string Url,
    string VideoId,
    string Status,
    bool? IsSuccess,
    DateTimeOffset? ProcessedAt);
/// <summary>Transcript backlog of one scope, counted by distinct YouTube video.</summary>
/// <param name="Pending">Videos that have no transcript row yet.</param>
/// <param name="Collected">Videos with a captured transcript.</param>
/// <param name="Unavailable">Videos marked as having no transcript.</param>
public sealed record TranscriptWorkInfo(int Pending, int Collected, int Unavailable);