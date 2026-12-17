namespace BookmarksReader.Services.Descriptions;

/// <summary>Progress of a description collection run.</summary>
/// <param name="Completed">Items handled so far (processed and reused).</param>
/// <param name="Total">Pending items known when the run started.</param>
/// <param name="Processed">Items finished by a processor or reported as unsupported.</param>
/// <param name="Failed">Items finished with <c>IsSuccess = false</c>.</param>
/// <param name="Unsupported">Items without a processor.</param>
/// <param name="Reused">Rows dropped because a processed description for the same URL existed.</param>
/// <param name="Created">Pending descriptions created at the start of the run.</param>
public sealed record DescriptionCollectionProgress(
    int Completed,
    int Total,
    int Processed,
    int Failed,
    int Unsupported,
    int Reused,
    int Created);
