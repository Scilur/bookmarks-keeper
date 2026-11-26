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
    int CreateDescriptionsForUnlinkedBookmarks();

    /// <summary>Returns the next pending description by identifier.</summary>
    DescriptionWorkItem? GetNextPendingDescription();

    /// <summary>Marks a pending description as being processed right now.</summary>
    bool MarkDescriptionInProcess(long descriptionId);

    /// <summary>Finds a processed description with the same URL, ignoring the excluded row.</summary>
    long? FindProcessedDescriptionId(string url, long excludeDescriptionId);

    /// <summary>Stores the processing result and moves the description to <c>Processed</c>.</summary>
    bool CompleteDescription(long descriptionId, string? content, bool isSuccess, string? errors, DateTimeOffset processedAt);

    /// <summary>Attaches a description to every bookmark with the same URL that has none yet.</summary>
    int LinkBookmarksToDescription(long descriptionId, string url);

    /// <summary>Deletes a description row that was superseded by an already processed one.</summary>
    bool DeleteDescription(long descriptionId);

    /// <summary>Inserts or updates the transcript of a video.</summary>
    TranscriptWriteResult SaveTranscript(TranscriptRecord record);

    /// <summary>Returns the stored transcript of a video, or <see langword="null"/>.</summary>
    TranscriptRecord? GetTranscript(string videoId);

    /// <summary>Number of bookmarks that point to the same video (same URL or containing the video id).</summary>
    int CountBookmarksForVideo(string url, string videoId);

    /// <summary>Bookmarks of one import, paged and optionally filtered by title or URL.</summary>
    PagedResult<BookmarkRow> GetBookmarks(long documentId, int page, int pageSize, string? search);

    /// <summary>One bookmark with the fields shown in the detail form.</summary>
    BookmarkRow? GetBookmark(long bookmarkId);

    /// <summary>Renames a bookmark; the URL is intentionally not editable.</summary>
    bool UpdateBookmarkTitle(long bookmarkId, string title);

    /// <summary>Folders of one import, paged and optionally filtered by title.</summary>
    PagedResult<FolderRow> GetFolders(long documentId, int page, int pageSize, string? search);

    /// <summary>One folder with the fields shown in the detail form.</summary>
    FolderRow? GetFolder(long folderId);

    /// <summary>Renames a folder, keeping the stored JSON in sync.</summary>
    bool UpdateFolderTitle(long folderId, string title);

    /// <summary>Descriptions linked to the bookmarks of one import, paged and filtered.</summary>
    PagedResult<DescriptionRow> GetDescriptions(long documentId, int page, int pageSize, string? search, string? status);

    /// <summary>One description with the stored JSON result and error text.</summary>
    DescriptionDetail? GetDescription(long descriptionId);
    /// <summary>Deletes one bookmark; descriptions left without references are removed.</summary>
    bool DeleteBookmark(long bookmarkId);

    /// <summary>Deletes a folder with its subtree; descriptions left without references are removed.</summary>
    bool DeleteFolder(long folderId);

    /// <summary>All import codes currently stored.</summary>
    IReadOnlyList<string> GetImportCodes();
}
