using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services.Descriptions;

/// <summary>
/// Drives the description collection: resets interrupted work, queues pending descriptions,
/// finds a processor for every URL through the factory and stores the produced results.
/// </summary>
/// <remarks>
/// A run can be limited to one import: only descriptions that belong to its bookmarks are taken.
/// The run can be interrupted at any moment; rows left in <c>InProcess</c> are moved back to
/// <c>NotProcessed</c> by the next run, while rows already in <c>Processed</c> are never touched.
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

    /// <summary>Runs the collection over every import until no pending description is left.</summary>
    public DescriptionCollectionResult Collect(CancellationToken cancellationToken = default) =>
        Collect(documentId: null, progress: null, resetInProcess: true, cancellationToken);

    /// <summary>
    /// Runs the collection for one import (<paramref name="documentId"/> is <see langword="null"/>
    /// for all imports) and reports progress after every handled item.
    /// </summary>
    public DescriptionCollectionResult Collect(
        long? documentId,
        IProgress<DescriptionCollectionProgress>? progress,
        bool resetInProcess,
        CancellationToken cancellationToken = default)
    {
        var resetToPending = resetInProcess ? _store.ResetInProcessDescriptions() : 0;
        var created = _store.CreateDescriptionsForUnlinkedBookmarks(documentId);
        var total = _store.CountPendingDescriptions(documentId);

        var processed = 0;
        var failed = 0;
        var unsupported = 0;
        var reused = 0;
        var completed = 0;

        progress?.Report(new DescriptionCollectionProgress(completed, total, processed, failed, unsupported, reused, created));

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var item = _store.GetNextPendingDescription(documentId);
            if (item is null)
            {
                break;
            }

            var handled = false;

            // The same URL may already have a finished description; then this row is redundant.
            if (_store.FindProcessedDescriptionId(item.Url, item.Id) is { } descriptionId)
            {
                _store.LinkBookmarksToDescription(descriptionId, item.Url);
                _store.DeleteDescription(item.Id);
                reused++;
                handled = true;
            }
            else if (_store.MarkDescriptionInProcess(item.Id))
            {
                var processor = _processorFactory.GetProcessor(item.Url);

                if (processor is null)
                {
                    // No processor accepts this URL: the link is finished without any result.
                    _store.CompleteDescription(item.Id, content: null, isSuccess: false, errors: null, DateTimeOffset.UtcNow);
                    _store.LinkBookmarksToDescription(item.Id, item.Url);
                    processed++;
                    failed++;
                    unsupported++;
                }
                else
                {
                    LinkProcessingResult result;
                    try
                    {
                        result = processor.Process(item.Url, cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        // The run stops in the middle of an item: hand the row back instead of
                        // leaving it in InProcess until the next API start.
                        _store.ReturnDescriptionToPending(item.Id);
                        throw;
                    }
                    catch (Exception exception)
                    {
                        // A crashing processor must not leave the row stuck in InProcess.
                        result = LinkProcessingResult.Failed(exception.Message);
                    }

                    var children = result.Children?
                        .Where(child => !string.IsNullOrWhiteSpace(child.VideoId))
                        .Select((child, index) => new ChildDescriptionInput(
                            child.Url,
                            child.VideoId!,
                            child.Description,
                            index))
                        .ToList();

                    _store.CompleteDescription(item.Id, result.Description, result.IsSuccess, result.Errors, DateTimeOffset.UtcNow, children);
                    _store.LinkBookmarksToDescription(item.Id, item.Url);

                    processed++;
                    if (!result.IsSuccess)
                    {
                        failed++;
                    }
                }

                handled = true;
            }

            if (handled)
            {
                completed++;
                progress?.Report(new DescriptionCollectionProgress(
                    completed, total, processed, failed, unsupported, reused, created));
            }
        }

        return new DescriptionCollectionResult(resetToPending, created, processed, failed, unsupported, reused);
    }
}
