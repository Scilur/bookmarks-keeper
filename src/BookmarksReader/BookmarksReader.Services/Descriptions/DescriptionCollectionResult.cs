namespace BookmarksReader.Services.Descriptions;

/// <summary>Statistics of one description collection run.</summary>
/// <param name="ResetToPending">Descriptions that were stuck in <c>InProcess</c> and moved back to <c>NotProcessed</c>.</param>
/// <param name="Created">New pending descriptions created for bookmarks without one.</param>
/// <param name="Processed">Descriptions finished by a processor or reported as unsupported.</param>
/// <param name="Failed">Of the processed ones, how many finished with <c>IsSuccess = false</c>.</param>
/// <param name="Unsupported">Of the processed ones, how many had no processor from the factory.</param>
/// <param name="Reused">Pending rows dropped because a processed description with the same URL already existed.</param>
public sealed record DescriptionCollectionResult(
    int ResetToPending,
    int Created,
    int Processed,
    int Failed,
    int Unsupported,
    int Reused);
