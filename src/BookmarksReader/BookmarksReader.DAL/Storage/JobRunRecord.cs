namespace BookmarksReader.DAL.Storage;

/// <summary>One run of a background job.</summary>
public sealed record JobRunRecord(
    long Id,
    string JobType,
    string? Mode,
    long? DocumentId,
    string? DocumentCode,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    int ProcessedCount,
    int FailedCount,
    int UnsupportedCount,
    int CreatedCount,
    int ReusedCount,
    string? Error);
