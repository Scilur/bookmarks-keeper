namespace BookmarksReader.Services.Descriptions;

/// <summary>
/// Processes a link URL and produces its description.
/// </summary>
public interface ILinkProcessor
{
    /// <summary>Tells whether this processor is able to handle the given URL.</summary>
    bool CanProcess(string url);

    /// <summary>
    /// Processes the URL. Implementations should return a failed result instead of throwing;
    /// only cancellation is allowed to escape.
    /// </summary>
    LinkProcessingResult Process(string url, CancellationToken cancellationToken = default);
}
