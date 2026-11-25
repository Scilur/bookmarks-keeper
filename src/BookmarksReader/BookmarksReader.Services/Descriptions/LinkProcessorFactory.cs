namespace BookmarksReader.Services.Descriptions;

/// <summary>
/// Default factory: asks every registered processor in order and returns the first one
/// that accepts the URL, or <see langword="null"/> when none does.
/// </summary>
public sealed class LinkProcessorFactory : ILinkProcessorFactory
{
    private readonly IReadOnlyList<ILinkProcessor> _processors;

    /// <summary>Creates a factory without processors: every URL is reported as unsupported.</summary>
    public LinkProcessorFactory()
        : this(Array.Empty<ILinkProcessor>())
    {
    }

    /// <summary>Creates a factory over the given processors; the order defines precedence.</summary>
    public LinkProcessorFactory(IEnumerable<ILinkProcessor> processors)
    {
        ArgumentNullException.ThrowIfNull(processors);
        _processors = processors.ToList();
    }

    /// <summary>Processors known to the factory, in precedence order.</summary>
    public IReadOnlyList<ILinkProcessor> Processors => _processors;

    public ILinkProcessor? GetProcessor(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return _processors.FirstOrDefault(processor => processor.CanProcess(url));
    }
}
