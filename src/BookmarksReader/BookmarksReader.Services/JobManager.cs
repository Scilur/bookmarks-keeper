using BookmarksReader.DAL.Storage;
using BookmarksReader.Services.Descriptions;

namespace BookmarksReader.Services;

/// <summary>A background job type available for starting.</summary>
/// <param name="Id">Stable identifier used by the API.</param>
/// <param name="Name">Human readable name.</param>
/// <param name="Description">What the job does.</param>
public sealed record JobTypeInfo(string Id, string Name, string Description);

/// <summary>Amount of work available for one scope.</summary>
/// <param name="Code">Import code; <see langword="null"/> is the aggregate over all imports.</param>
/// <param name="Pending">Records a Start run would handle right now.</param>
/// <param name="Failed">Records stored as failed and available for a retry.</param>
/// <param name="TranscriptPending">Videos that have no transcript row yet.</param>
/// <param name="TranscriptDone">Videos with a transcript or marked as having none.</param>
public sealed record JobWorkInfo(
    string? Code,
    int Pending,
    int Failed,
    int TranscriptPending = 0,
    int TranscriptDone = 0);

/// <summary>State of a running job.</summary>
public sealed record JobSnapshot(
    long RunId,
    string JobType,
    string? DocumentCode,
    string Mode,
    string Status,
    DateTimeOffset StartedAt,
    int Completed,
    int Total,
    int Processed,
    int Failed,
    int Unsupported,
    int Created,
    int Reused);

/// <summary>
/// Starts, stops and tracks background jobs. Several jobs can run in parallel, but only one run of
/// the same type and scope (a single import or all imports) at a time.
/// </summary>
public sealed class JobManager
{
    /// <summary>Identifier of the description collection job.</summary>
    public const string DescriptionsJobType = "descriptions";

    /// <summary>
    /// Identifier of the transcript collection job. The transcripts themselves are captured by the
    /// browser extension; the run reports how many videos are still without one.
    /// </summary>
    public const string TranscriptsJobType = "transcripts";

    /// <summary>How often the transcript backlog is counted again while the job runs.</summary>
    public static readonly TimeSpan TranscriptPollInterval = TimeSpan.FromSeconds(5);

    /// <summary>Processes records that have no result yet.</summary>
    public const string ModePending = "pending";

    /// <summary>Resets every record of the import, successful ones included, and processes them again.</summary>
    public const string ModeAll = "all";

    /// <summary>Resets only the records whose last processing failed and processes them again.</summary>
    public const string ModeFailed = "failed";

    private static readonly JobTypeInfo[] Types =
    {
        new(DescriptionsJobType, "Description collection", "Collects descriptions for bookmarks that have none yet."),
        new(
            TranscriptsJobType,
            "Transcript collection",
            "Tracks the transcripts the browser extension captures for the selected import; videos without captions are marked as processed."),
    };

    private readonly IBookmarkStore _store;
    private readonly ILinkProcessorFactory _processorFactory;
    private readonly JobEventBus _events;
    private readonly object _sync = new();
    private readonly Dictionary<long, RunningJob> _running = new();

    public JobManager(IBookmarkStore store, ILinkProcessorFactory processorFactory, JobEventBus events)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(processorFactory);
        ArgumentNullException.ThrowIfNull(events);

        _store = store;
        _processorFactory = processorFactory;
        _events = events;
    }

    /// <summary>Available job types, in display order.</summary>
    public IReadOnlyList<JobTypeInfo> GetJobTypes() => Types;

    /// <summary>Queued and failed records per import, plus the aggregate over all imports.</summary>
    public IReadOnlyList<JobWorkInfo> GetWork()
    {
        var all = _store.CountTranscriptWork(documentId: null);
        var work = new List<JobWorkInfo>
        {
            new(
                null,
                _store.CountPendingWork(null),
                _store.CountFailedDescriptions(null),
                all.Pending,
                all.Collected + all.Unavailable),
        };

        foreach (var document in _store.GetDocuments())
        {
            if (string.IsNullOrWhiteSpace(document.Code))
            {
                continue;
            }

            var transcripts = _store.CountTranscriptWork(document.Id);

            work.Add(new JobWorkInfo(
                document.Code,
                _store.CountPendingWork(document.Id),
                _store.CountFailedDescriptions(document.Id),
                transcripts.Pending,
                transcripts.Collected + transcripts.Unavailable));
        }

        return work;
    }

    /// <summary>Snapshots of currently running jobs.</summary>
    public IReadOnlyList<JobSnapshot> GetActiveJobs()
    {
        lock (_sync)
        {
            return _running.Values
                .OrderBy(job => job.StartedAt)
                .Select(job => job.ToSnapshot())
                .ToList();
        }
    }

    /// <summary>Events about progress and history changes.</summary>
    public JobEventBus.JobSubscription Subscribe() => _events.Subscribe();

    /// <summary>Starts a job for one import, or for all imports when the code is empty.</summary>
    /// <exception cref="ArgumentException">Unknown job type or mode, or a restart without an import.</exception>
    /// <exception cref="KeyNotFoundException">Unknown import code.</exception>
    /// <exception cref="InvalidOperationException">The same job and scope is already running.</exception>
    public JobSnapshot Start(string jobType, string? documentCode, string mode = ModePending)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobType);

        if (!Types.Any(type => string.Equals(type.Id, jobType, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException($"Unknown job type \"{jobType}\".", nameof(jobType));
        }

        var normalizedMode = NormalizeMode(mode);

        StoredDocument? document = null;

        if (!string.IsNullOrWhiteSpace(documentCode))
        {
            document = _store.GetDocumentByCode(documentCode)
                ?? throw new KeyNotFoundException($"There is no import with code \"{documentCode}\".");
        }
        else if (normalizedMode != ModePending)
        {
            throw new ArgumentException("A restart needs an import code.", nameof(documentCode));
        }

        if (string.Equals(jobType, TranscriptsJobType, StringComparison.OrdinalIgnoreCase))
        {
            if (normalizedMode != ModePending)
            {
                throw new ArgumentException("The transcript job has no restart modes.", nameof(mode));
            }

            if (_store.CountTranscriptWork(document?.Id).Pending == 0)
            {
                throw new InvalidOperationException(
                    "There is nothing to collect for this scope: every video already has a transcript or is marked as unavailable.");
            }
        }
        else
        {
            // A run without any work only produces an empty history row; refuse it instead.
            if (normalizedMode == ModePending && _store.CountPendingWork(document?.Id) == 0)
            {
                throw new InvalidOperationException(
                    "There is nothing to process for this scope. Use \"Reprocess all\" or \"Retry failed\".");
            }

            if (document is not null && normalizedMode == ModeAll && document.BookmarkCount == 0)
            {
                throw new InvalidOperationException($"Import \"{document.Code}\" has no bookmarks.");
            }
        }

        lock (_sync)
        {
            // A restart rewrites the queue, so it may not overlap any run of the same type.
            var conflict = _running.Values.Any(job =>
                string.Equals(job.JobType, jobType, StringComparison.OrdinalIgnoreCase) &&
                (normalizedMode != ModePending || job.DocumentId == document?.Id));

            if (conflict)
            {
                throw new InvalidOperationException("This job is already running for the selected scope.");
            }
        }

        if (document is not null && normalizedMode != ModePending)
        {
            var reset = _store.ResetDescriptionsForDocument(document.Id, onlyFailed: normalizedMode == ModeFailed);

            if (normalizedMode == ModeFailed && reset == 0)
            {
                throw new InvalidOperationException("There are no failed records for this scope.");
            }
        }

        var startedAt = DateTimeOffset.UtcNow;
        var runId = _store.CreateJobRun(jobType, normalizedMode, document?.Id, document?.Code, startedAt);
        var running = new RunningJob(runId, jobType, normalizedMode, document?.Id, document?.Code, startedAt);

        if (string.Equals(jobType, TranscriptsJobType, StringComparison.OrdinalIgnoreCase))
        {
            // The first poll happens only after the interval, so the snapshot returned to the client
            // must already carry the backlog it is going to work through.
            var work = _store.CountTranscriptWork(document?.Id);
            running.Total = work.Pending;
        }

        lock (_sync)
        {
            _running[runId] = running;
        }

        PublishSnapshot(running, force: true);
        _ = Task.Run(() => RunAsync(running));
        return running.ToSnapshot();
    }

    /// <summary>Requests cancellation of a running job; repeated calls are harmless.</summary>
    public bool Stop(long runId)
    {
        lock (_sync)
        {
            if (!_running.TryGetValue(runId, out var job))
            {
                return false;
            }

            if (job.Status == "Stopping")
            {
                return true;
            }

            job.Status = "Stopping";
            job.Cancellation.Cancel();
        }

        PublishSnapshot(null, force: true);
        return true;
    }

    /// <summary>Completed and interrupted runs, newest first.</summary>
    public IReadOnlyList<JobRunRecord> GetHistory(int take) => _store.GetJobRuns(take);

    /// <summary>Deletes one finished run.</summary>
    public bool DeleteHistory(long runId)
    {
        var deleted = _store.DeleteJobRun(runId);

        if (deleted)
        {
            _events.Publish(new JobEvent("history", GetActiveJobs()));
        }

        return deleted;
    }

    /// <summary>Deletes every finished run and returns the number of removed rows.</summary>
    public int ClearHistory()
    {
        var deleted = _store.ClearJobRuns();
        _events.Publish(new JobEvent("history", GetActiveJobs()));
        return deleted;
    }

    /// <summary>Marks runs left in <c>Running</c> by a previous process as interrupted.</summary>
    public void RecoverInterruptedRuns()
    {
        // Rows left "InProcess" belong to a previous process; running jobs must not reset each other.
        _store.ResetInProcessDescriptions();
        _store.MarkRunningJobRunsInterrupted(DateTimeOffset.UtcNow);
    }

    private static string NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return ModePending;
        }

        var normalized = mode.Trim().ToLowerInvariant();
        return normalized switch
        {
            ModePending or ModeAll or ModeFailed => normalized,
            _ => throw new ArgumentException($"Unknown job mode \"{mode}\".", nameof(mode)),
        };
    }

    private async Task RunAsync(RunningJob job)
    {
        try
        {
            if (string.Equals(job.JobType, TranscriptsJobType, StringComparison.OrdinalIgnoreCase))
            {
                await RunTranscriptsAsync(job);
            }
            else
            {
                RunDescriptions(job);
            }

            Finish(job, "Completed", result: null, error: null);
        }
        catch (OperationCanceledException)
        {
            Finish(job, "Stopped", result: null, error: null);
        }
        catch (Exception exception)
        {
            Finish(job, "Failed", result: null, error: exception.Message);
        }
    }

    /// <summary>
    /// Watches the transcript backlog of one scope: the browser extension stores transcripts (or a
    /// marker that a video has none) in the background, so the run only recounts the rows every
    /// five seconds and finishes when nothing is pending any more.
    /// </summary>
    private async Task RunTranscriptsAsync(RunningJob job)
    {
        var start = _store.CountTranscriptWork(job.DocumentId);

        ApplyTranscriptProgress(job, start, start);
        PublishSnapshot(job, force: true);

        while (true)
        {
            await Task.Delay(TranscriptPollInterval, job.Cancellation.Token);

            var current = _store.CountTranscriptWork(job.DocumentId);

            ApplyTranscriptProgress(job, start, current);
            PublishSnapshot(job, force: true);

            if (current.Pending == 0)
            {
                return;
            }
        }
    }

    private void ApplyTranscriptProgress(RunningJob job, TranscriptWorkInfo start, TranscriptWorkInfo current)
    {
        lock (_sync)
        {
            // The bar follows the records that were pending when the run started; the counters show
            // what actually happened while it was running.
            job.Total = start.Pending;
            job.Completed = Math.Clamp(start.Pending - current.Pending, 0, start.Pending);
            job.Processed = Math.Max(0, current.Collected - start.Collected);
            job.Failed = Math.Max(0, current.Unavailable - start.Unavailable);
            job.Unsupported = 0;
            job.Created = 0;
            job.Reused = 0;
        }
    }

    private void RunDescriptions(RunningJob job)
    {
        var progress = new ActionProgress<DescriptionCollectionProgress>(value =>
            {
                lock (_sync)
                {
                    job.Completed = value.Completed;
                    job.Total = value.Total;
                    job.Processed = value.Processed;
                    job.Failed = value.Failed;
                    job.Unsupported = value.Unsupported;
                    job.Created = value.Created;
                    job.Reused = value.Reused;
                }

                PublishSnapshot(job, force: false);
            });

        var result = new DescriptionCollector(_store, _processorFactory)
            .Collect(job.DocumentId, progress, resetInProcess: false, job.Cancellation.Token);

        lock (_sync)
        {
            job.Processed = result.Processed;
            job.Failed = result.Failed;
            job.Unsupported = result.Unsupported;
            job.Created = result.Created;
            job.Reused = result.Reused;
        }
    }

    private void Finish(RunningJob job, string status, DescriptionCollectionResult? result, string? error)
    {
        int processed;
        int failed;
        int unsupported;
        int created;
        int reused;

        lock (_sync)
        {
            processed = result?.Processed ?? job.Processed;
            failed = result?.Failed ?? job.Failed;
            unsupported = result?.Unsupported ?? job.Unsupported;
            created = result?.Created ?? job.Created;
            reused = result?.Reused ?? job.Reused;
            _running.Remove(job.RunId);
        }

        _store.FinishJobRun(job.RunId, status, DateTimeOffset.UtcNow, processed, failed, unsupported, created, reused, error);

        // The run left the active list: drop the row first, then let the history reload. Without the
        // snapshot the browser would keep showing a finished job and offer a Stop that no longer works.
        _events.Publish(new JobEvent("snapshot", GetActiveJobs()));
        _events.Publish(new JobEvent("history", GetActiveJobs()));
    }

    private void PublishSnapshot(RunningJob? job, bool force)
    {
        if (job is not null && !force)
        {
            var now = DateTimeOffset.UtcNow;
            var last = job.LastPublishedAt;

            // Progress arrives once per handled item; 4 updates per second are enough for the UI.
            if (now - last < TimeSpan.FromMilliseconds(250))
            {
                return;
            }

            job.LastPublishedAt = now;
        }

        _events.Publish(new JobEvent("snapshot", GetActiveJobs()));
    }

    private sealed class ActionProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;

        public ActionProgress(Action<T> report) => _report = report;

        public void Report(T value) => _report(value);
    }

    private sealed class RunningJob
    {
        public RunningJob(
            long runId,
            string jobType,
            string mode,
            long? documentId,
            string? documentCode,
            DateTimeOffset startedAt)
        {
            RunId = runId;
            JobType = jobType;
            Mode = mode;
            DocumentId = documentId;
            DocumentCode = documentCode;
            StartedAt = startedAt;
            Cancellation = new CancellationTokenSource();
        }

        public long RunId { get; }

        public string JobType { get; }

        public string Mode { get; }

        public long? DocumentId { get; }

        public string? DocumentCode { get; }

        public DateTimeOffset StartedAt { get; }

        public CancellationTokenSource Cancellation { get; }

        public string Status { get; set; } = "Running";

        public DateTimeOffset LastPublishedAt { get; set; } = DateTimeOffset.MinValue;

        public int Completed { get; set; }

        public int Total { get; set; }

        public int Processed { get; set; }

        public int Failed { get; set; }

        public int Unsupported { get; set; }

        public int Created { get; set; }

        public int Reused { get; set; }

        public JobSnapshot ToSnapshot() => new(
            RunId, JobType, DocumentCode, Mode, Status, StartedAt,
            Completed, Total, Processed, Failed, Unsupported, Created, Reused);
    }
}
