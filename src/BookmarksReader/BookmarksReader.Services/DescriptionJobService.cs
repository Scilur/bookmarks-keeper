using BookmarksReader.DAL.Storage;
using BookmarksReader.Services.Descriptions;

namespace BookmarksReader.Services;

/// <summary>Snapshot of the background description collection.</summary>
/// <param name="State">One of <c>Idle</c>, <c>Running</c>, <c>Stopping</c>, <c>Faulted</c>.</param>
/// <param name="StartedAt">When the current or last run started.</param>
/// <param name="FinishedAt">When the last run finished.</param>
/// <param name="LastResult">Summary of the last finished run.</param>
/// <param name="LastError">Error of the last run, if it failed.</param>
public sealed record DescriptionJobStatus(
    string State,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DescriptionCollectionResult? LastResult,
    string? LastError);

/// <summary>
/// Runs the description collection in the background and allows it to be stopped by the
/// administration UI. Only one run can be active at a time.
/// </summary>
public sealed class DescriptionJobService
{
    private readonly IBookmarkStore _store;
    private readonly ILinkProcessorFactory _processorFactory;
    private readonly object _sync = new();

    private CancellationTokenSource? _cancellation;
    private string _state = "Idle";
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _finishedAt;
    private DescriptionCollectionResult? _lastResult;
    private string? _lastError;

    public DescriptionJobService(IBookmarkStore store, ILinkProcessorFactory processorFactory)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(processorFactory);

        _store = store;
        _processorFactory = processorFactory;
    }

    /// <summary>Current state of the job.</summary>
    public DescriptionJobStatus GetStatus()
    {
        lock (_sync)
        {
            return new DescriptionJobStatus(_state, _startedAt, _finishedAt, _lastResult, _lastError);
        }
    }

    /// <summary>Starts a run; returns <see langword="false"/> when a run is already active.</summary>
    public bool Start()
    {
        lock (_sync)
        {
            if (_state is "Running" or "Stopping")
            {
                return false;
            }

            _cancellation = new CancellationTokenSource();
            _state = "Running";
            _startedAt = DateTimeOffset.UtcNow;
            _finishedAt = null;
            _lastError = null;

            var token = _cancellation.Token;
            _ = Task.Run(() => RunAsync(token));

            return true;
        }
    }

    /// <summary>Requests cancellation; returns <see langword="false"/> when nothing is running.</summary>
    public bool Stop()
    {
        lock (_sync)
        {
            if (_state != "Running" || _cancellation is null)
            {
                return false;
            }

            _state = "Stopping";
            _cancellation.Cancel();
            return true;
        }
    }

    private void RunAsync(CancellationToken token)
    {
        try
        {
            var result = new DescriptionCollector(_store, _processorFactory).Collect(token);

            lock (_sync)
            {
                _lastResult = result;
                _state = "Idle";
                _finishedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _state = "Idle";
                _finishedAt = DateTimeOffset.UtcNow;
            }
        }
        catch (Exception exception)
        {
            lock (_sync)
            {
                _lastError = exception.Message;
                _state = "Faulted";
                _finishedAt = DateTimeOffset.UtcNow;
            }
        }
        finally
        {
            lock (_sync)
            {
                _cancellation?.Dispose();
                _cancellation = null;
            }
        }
    }
}
