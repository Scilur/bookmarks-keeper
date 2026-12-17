namespace BookmarksReader.DAL.Bookmarks;

/// <summary>One description stored in the imported file.</summary>
/// <param name="Url">Link the description belongs to.</param>
/// <param name="Status"><c>Processed</c>, <c>NotProcessed</c> or <c>InProcess</c>.</param>
/// <param name="IsSuccess">Result flag, when the file carries it.</param>
/// <param name="ResultJson">Collected payload as raw JSON.</param>
/// <param name="ErrorsJson">Errors reported by the processor as raw JSON.</param>
/// <param name="CreatedAt">When the description row was created.</param>
/// <param name="ProcessedAt">When the description was collected; used to keep the later copy.</param>
public sealed record ImportedDescription(
    string Url,
    string Status,
    bool? IsSuccess,
    string? ResultJson,
    string? ErrorsJson,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? ProcessedAt);
