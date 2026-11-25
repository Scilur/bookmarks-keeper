namespace BookmarksReader.Services.Descriptions;

/// <summary>Selects a processor for a link URL.</summary>
public interface ILinkProcessorFactory
{
    /// <summary>Returns a processor able to handle the URL, or <see langword="null"/> when none matches.</summary>
    ILinkProcessor? GetProcessor(string url);
}
