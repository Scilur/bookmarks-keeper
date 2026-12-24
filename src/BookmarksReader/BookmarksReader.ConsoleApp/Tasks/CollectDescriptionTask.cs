using BookmarksReader.ConsoleApp.Cli;
using BookmarksReader.Services.Descriptions;
using BookmarksReader.Services.Descriptions.Youtube;
using BookmarksReader.DAL.Storage;

namespace BookmarksReader.ConsoleApp.Tasks;

/// <summary>
/// Collects descriptions for every bookmark that does not have one yet, using the processors
/// provided by the link processor factory.
/// </summary>
public sealed class CollectDescriptionTask : ITask
{
    private readonly ILinkProcessorFactory _processorFactory;

    /// <summary>Creates the task with the built-in processors.</summary>
    public CollectDescriptionTask()
        : this(new LinkProcessorFactory(new ILinkProcessor[]
        {
            new YoutubeVideoProcessor(),
            new YoutubeCollectionProcessor(),
        }))
    {
    }

    /// <summary>Creates the task with a specific processor factory.</summary>
    public CollectDescriptionTask(ILinkProcessorFactory processorFactory)
    {
        ArgumentNullException.ThrowIfNull(processorFactory);
        _processorFactory = processorFactory;
    }

    public string Name => "-collect-description";

    public string Usage => "-collect-description [-database <path-to-db>]";

    public string Description => "collect descriptions for bookmarks that have none yet";

    public IReadOnlyCollection<string> SupportedOptions => Array.Empty<string>();

    public int Execute(TaskContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Positionals.Count != 0)
        {
            context.UserInterface.WriteError($"Usage: BookmarksReader {Usage}");
            return ExitCodes.UsageError;
        }

        var collector = new DescriptionCollector(context.Store, _processorFactory);
        var result = collector.Collect();

        context.UserInterface.WriteLine($"Database:         {context.DatabasePath}");
        context.UserInterface.WriteLine($"Reset to pending: {result.ResetToPending:N0}");
        context.UserInterface.WriteLine($"Created:          {result.Created:N0}");
        context.UserInterface.WriteLine($"Processed:        {result.Processed:N0} (failed: {result.Failed:N0}, no processor: {result.Unsupported:N0})");
        context.UserInterface.WriteLine($"Reused existing:  {result.Reused:N0}");

        if (_processorFactory is LinkProcessorFactory { Processors.Count: 0 })
        {
            context.UserInterface.WriteLine("Note: no link processors are registered; every link is marked as processed without a result.");
        }

        return ExitCodes.Success;
    }
}
