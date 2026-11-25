using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services.Descriptions;

/// <summary>
/// Drives the description collection: resets interrupted work, queues pending descriptions,
/// finds a processor for every URL through the factory and stores the produced results.
/// </summary>
/// <remarks>
/// The run can be interrupted at any moment. Rows left in <c>InProcess</c> are moved back to
/// <c>NotProcessed</c> by the next run, while rows already in <c>Processed</c> are never touched.
/// A description is shared by every bookmark with the same URL, so a finished description is
/// linked to all matching bookmarks instead of being collected again.
/// </remarks>
public sealed class DescriptionCollector
{
    private readonly IBookmarkStore _store;
    private readonly ILinkProcessorFactory _processorFactory;

    public DescriptionCollector(IBookmarkStore store, ILinkProcessorFactory processorFactory)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(processorFactory);

        _store = store;
        _processorFactory = processorFactory;
    }

    /// <summary>Runs the collection until no pending description is left.</summary>
    public DescriptionCollectionResult Collect(CancellationToken cancellationToken = default)
    {
        var resetToPending = _store.ResetInProcessDescriptions();
        var created = _store.CreateDescriptionsForUnlinkedBookmarks();

        var processed = 0;
        var failed = 0;
        var unsupported = 0;
        var reused = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var item = _store.GetNextPendingDescription();
            if (item is null)
            {
                break;
            }

            // The same URL may already have a finished description; then this row is redundant.
            if (_store.FindProcessedDescriptionId(item.Url, item.Id) is { } descriptionId)
            {
                _store.LinkBookmarksToDescription(descriptionId, item.Url);
                _store.DeleteDescription(item.Id);
                reused++;
                continue;
            }

            if (!_store.MarkDescriptionInProcess(item.Id))
            {
                // The row was taken by another run; leave it to that run.
                continue;
            }

            var processor = _processorFactory.GetProcessor(item.Url);

            if (processor is null)
            {
                // No processor accepts this URL: the link is finished without any result.
                _store.CompleteDescription(item.Id, content: null, isSuccess: false, errors: null, DateTimeOffset.UtcNow);
                _store.LinkBookmarksToDescription(item.Id, item.Url);
                processed++;
                failed++;
                unsupported++;
                continue;
            }

            LinkProcessingResult result;
            try
            {
                result = processor.Process(item.Url);
            }
            catch (Exception exception)
            {
                // A crashing processor must not leave the row stuck in InProcess.
                result = LinkProcessingResult.Failed(exception.Message);
            }

            _store.CompleteDescription(item.Id, result.Description, result.IsSuccess, result.Errors, DateTimeOffset.UtcNow);
            _store.LinkBookmarksToDescription(item.Id, item.Url);

            processed++;
            if (!result.IsSuccess)
            {
                failed++;
            }
        }

        return new DescriptionCollectionResult(resetToPending, created, processed, failed, unsupported, reused);
    }
}
