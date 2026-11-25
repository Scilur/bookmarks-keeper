namespace BookmarksReader.DAL.Storage;

/// <summary>
/// Processing statistics of one import (or of all imports together).
/// </summary>
/// <param name="Folders">Number of folders.</param>
/// <param name="Links">Number of links (bookmarks with a non-empty URL).</param>
/// <param name="SuccessTotal">Links whose description was collected successfully.</param>
/// <param name="FailedTotal">Links whose description was collected with errors.</param>
/// <param name="SuccessLast24Hours">Successful links processed within 24 hours before the last processed record.</param>
/// <param name="FailedLast24Hours">Failed links processed within 24 hours before the last processed record.</param>
/// <param name="SuccessLastHour">Successful links processed within one hour before the last processed record.</param>
/// <param name="FailedLastHour">Failed links processed within one hour before the last processed record.</param>
/// <param name="LastProcessedAt">Timestamp of the most recently processed description, if any.</param>
public sealed record ImportStatistics(
    long Folders,
    long Links,
    long SuccessTotal,
    long FailedTotal,
    long SuccessLast24Hours,
    long FailedLast24Hours,
    long SuccessLastHour,
    long FailedLastHour,
    DateTimeOffset? LastProcessedAt);
