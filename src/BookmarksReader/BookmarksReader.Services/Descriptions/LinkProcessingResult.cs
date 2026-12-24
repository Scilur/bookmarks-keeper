namespace BookmarksReader.Services.Descriptions;

/// <summary>
/// A separate item produced together with the main description, for example one video of a
/// playlist or channel. The collector stores it as a child description of the main row.
/// </summary>
/// <param name="Url">Link of the item; for a video this is its watch URL.</param>
/// <param name="VideoId">YouTube video identifier when the item is a video.</param>
/// <param name="Description">JSON document produced for the item.</param>
public sealed record LinkProcessingChild(string Url, string? VideoId, string Description);

/// <summary>Result of processing one link URL.</summary>
/// <param name="IsSuccess">Whether the processor completed without errors.</param>
/// <param name="Description">JSON document produced by the processor; used when <paramref name="IsSuccess"/> is <see langword="true"/>.</param>
/// <param name="Errors">Error text produced by the processor; used when <paramref name="IsSuccess"/> is <see langword="false"/>.</param>
/// <param name="Children">Additional items discovered while processing the link (playlist or channel videos), in display order.</param>
public sealed record LinkProcessingResult(
    bool IsSuccess,
    string? Description,
    string? Errors,
    IReadOnlyList<LinkProcessingChild>? Children = null)
{
    /// <summary>Creates a failed result with an error message.</summary>
    public static LinkProcessingResult Failed(string error) => new(false, null, error);
}
