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

/// <summary>A child description stored for one video of a playlist or channel.</summary>
/// <param name="Url">Watch URL of the video.</param>
/// <param name="VideoId">YouTube video identifier.</param>
/// <param name="ResultJson">Video description JSON.</param>
/// <param name="Position">Position in the playlist or channel order.</param>
public sealed record ChildDescriptionInput(string Url, string VideoId, string ResultJson, int Position);

/// <summary>A video of a collection with its stored description and transcript status.</summary>
public sealed record DescriptionVideoRow(
    long Id,
    string Url,
    string? VideoId,
    int Position,
    string? ResultJson,
    string? TranscriptStatus);
