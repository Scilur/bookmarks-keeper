using BookmarksReader.DAL.Bookmarks;

namespace BookmarksReader.DAL.Storage;

/// <summary>
/// Storage contract used by the service layer. Implementations are responsible for the physical
/// database, so the storage engine can be replaced without touching the services.
/// </summary>
public interface IBookmarkStore
{
    /// <summary>Imports a parsed bookmarks file under a unique code and returns the document identifier.</summary>
    /// <exception cref="DuplicateImportCodeException">An import with this code already exists.</exception>
    long Import(BookmarksData data, string code);

    /// <summary>Writes the document with its metadata and collected descriptions as JSON.</summary>
    void ExportJsonWithDescriptions(long documentId, Stream destination);

    /// <summary>
    /// Writes collected descriptions and transcripts as a metadata document; every import when
    /// <paramref name="documentId"/> is <see langword="null"/>. The part selects the sections.
    /// </summary>
    void ExportMetadata(long? documentId, string? code, MetadataPart part, Stream destination);

    /// <summary>
    /// Merges a metadata document into the database; the later copy of a row wins. Only the
    /// sections named by <paramref name="part"/> are applied.
    /// </summary>
    MetadataImportResult ImportMetadata(Stream source, MetadataPart part);

    /// <summary>List of imported documents, newest first.</summary>
    IReadOnlyList<StoredDocument> GetDocuments();

    StoredDocument? GetDocument(long documentId);

    StoredDocument? GetDocumentByCode(string code);

    /// <summary>Deletes a document together with all of its nodes.</summary>
    bool DeleteDocument(long documentId);

    /// <summary>Deletes every import and all of its nodes; returns the number of removed imports.</summary>
    int DeleteAllImports();

    /// <summary>Processing statistics of one import, or of all imports when the identifier is <see langword="null"/>.</summary>
    ImportStatistics GetStatistics(long? documentId);

    /// <summary>Moves descriptions stuck in <c>InProcess</c> back to <c>NotProcessed</c>.</summary>
    int ResetInProcessDescriptions();

    /// <summary>Creates pending descriptions for bookmarks that have none.</summary>
    int CreateDescriptionsForUnlinkedBookmarks(long? documentId = null);

    /// <summary>Returns the next pending description by identifier.</summary>
    DescriptionWorkItem? GetNextPendingDescription(long? documentId = null);

    /// <summary>
    /// Number of records a collection run would handle: queued descriptions plus links without any
    /// description. Zero means the run would finish immediately.
    /// </summary>
    int CountPendingWork(long? documentId);

    /// <summary>Number of descriptions stored as failed for the import (or for all imports).</summary>
    int CountFailedDescriptions(long? documentId);

    /// <summary>Moves one <c>InProcess</c> description back to <c>NotProcessed</c>.</summary>
    bool ReturnDescriptionToPending(long descriptionId);

    /// <summary>Marks a pending description as being processed right now.</summary>
    bool MarkDescriptionInProcess(long descriptionId);

    /// <summary>Finds a processed description with the same URL, ignoring the excluded row.</summary>
    long? FindProcessedDescriptionId(string url, long excludeDescriptionId);

    /// <summary>
    /// Stores the processing result and moves the description to <c>Processed</c>. Child
    /// descriptions of a playlist or channel are replaced with the given items (none when null).
    /// </summary>
    bool CompleteDescription(
        long descriptionId,
        string? content,
        bool isSuccess,
        string? errors,
        DateTimeOffset processedAt,
        IReadOnlyList<ChildDescriptionInput>? children = null);

    /// <summary>Videos stored as child descriptions of a collection description, in display order.</summary>
    IReadOnlyList<DescriptionVideoRow> GetDescriptionChildren(long descriptionId);

    /// <summary>Attaches a description to every bookmark with the same URL that has none yet.</summary>
    int LinkBookmarksToDescription(long descriptionId, string url);

    /// <summary>Deletes a description row that was superseded by an already processed one.</summary>
    bool DeleteDescription(long descriptionId);

    /// <summary>Inserts or updates the transcript of a video.</summary>
    TranscriptWriteResult SaveTranscript(TranscriptRecord record);

    /// <summary>Returns the stored transcript of a video, or <see langword="null"/>.</summary>
    TranscriptRecord? GetTranscript(string videoId);

    /// <summary>Status of the stored transcript for each of the given video identifiers.</summary>
    IReadOnlyDictionary<string, string> GetTranscriptStatuses(IReadOnlyCollection<string> videoIds);

    /// <summary>Transcript backlog of one scope, counted by distinct YouTube video.</summary>
    TranscriptWorkInfo CountTranscriptWork(long? documentId);

    /// <summary>Transcript of the video a bookmark points to, if one was captured.</summary>
    TranscriptRecord? GetTranscriptByBookmark(long bookmarkId);

    /// <summary>Number of bookmarks that point to the same video (same URL or containing the video id).</summary>
    int CountBookmarksForVideo(string url, string videoId);

    /// <summary>Bookmarks of one import, paged and optionally filtered by title or URL.</summary>
    PagedResult<BookmarkRow> GetBookmarks(long documentId, int page, int pageSize, string? search, long? folderId = null);

    /// <summary>One bookmark with the fields shown in the detail form.</summary>
    BookmarkRow? GetBookmark(long bookmarkId);

    /// <summary>Renames a bookmark; the URL is intentionally not editable.</summary>
    bool UpdateBookmarkTitle(long bookmarkId, string title);

    /// <summary>Folders of one import, paged and optionally filtered by title.</summary>
    PagedResult<FolderRow> GetFolders(long documentId, int page, int pageSize, string? search);

    /// <summary>
    /// Direct children of a folder (roots when <paramref name="parentId"/> is <see langword="null"/>)
    /// with the counters of their own level.
    /// </summary>
    IReadOnlyList<FolderChildRow> GetFolderChildren(long documentId, long? parentId);

    /// <summary>One folder with the fields shown in the detail form.</summary>
    FolderRow? GetFolder(long folderId);

    /// <summary>Renames a folder, keeping the stored JSON in sync.</summary>
    bool UpdateFolderTitle(long folderId, string title);

    /// <summary>Descriptions linked to the bookmarks of one import, paged and filtered.</summary>
    PagedResult<DescriptionRow> GetDescriptions(long documentId, int page, int pageSize, string? search, string? status);

    /// <summary>
    /// Descriptions of YouTube videos without transcripts, optionally restricted to an import code.
    /// </summary>
    IReadOnlyList<DescriptionWithoutTranscriptRow> GetDescriptionsWithoutTranscript(int take, string importCode);

    /// <summary>One description with the stored JSON result and error text.</summary>
    DescriptionDetail? GetDescription(long descriptionId);
    /// <summary>Deletes one bookmark; descriptions left without references are removed.</summary>
    bool DeleteBookmark(long bookmarkId);

    /// <summary>Deletes a folder with its subtree; descriptions left without references are removed.</summary>
    bool DeleteFolder(long folderId);

    /// <summary>All import codes currently stored.</summary>
    IReadOnlyList<string> GetImportCodes();
    /// <summary>Number of pending descriptions that belong to the import (or to all imports).</summary>
    int CountPendingDescriptions(long? documentId);

    /// <summary>Creates a run row for a background job and returns its identifier.</summary>
    long CreateJobRun(string jobType, string? mode, long? documentId, string? documentCode, DateTimeOffset startedAt);

    /// <summary>Finishes a job run with the collected counters.</summary>
    bool FinishJobRun(long runId, string status, DateTimeOffset finishedAt, int processed, int failed, int unsupported, int created, int reused, string? error);

    /// <summary>
    /// Moves the descriptions of one import back to the queue and unlinks them from its bookmarks.
    /// With <paramref name="onlyFailed"/> only rows stored with <c>is_success = 0</c> are reset.
    /// Returns the number of affected descriptions.
    /// </summary>
    int ResetDescriptionsForDocument(long documentId, bool onlyFailed);

    /// <summary>Deletes one finished job run; a running run is kept.</summary>
    bool DeleteJobRun(long runId);

    /// <summary>Deletes every finished job run; returns the number of removed rows.</summary>
    int ClearJobRuns();

    /// <summary>Recent job runs, newest first.</summary>
    IReadOnlyList<JobRunRecord> GetJobRuns(int take);

    /// <summary>Marks runs left in <c>Running</c> by a previous process as <c>Interrupted</c>.</summary>
    int MarkRunningJobRunsInterrupted(DateTimeOffset finishedAt);
}