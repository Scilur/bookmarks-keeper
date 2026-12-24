namespace BookmarksReader.DAL.Storage;

/// <summary>A page of rows together with the total row count.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int TotalCount, int Page, int PageSize)
{
    /// <summary>Total number of pages for the requested page size.</summary>
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

/// <summary>A bookmark row prepared for the administration grid.</summary>
public sealed record BookmarkRow(
    long Id,
    string? Title,
    string? Url,
    long DocumentId,
    string? DocumentCode,
    long? FolderId,
    string? FolderTitle,
    long? DescriptionId,
    string? DescriptionStatus,
    bool? DescriptionIsSuccess,
    long? DateAddedMilliseconds,
    string? DescriptionResultJson,
    string? DescriptionErrorsJson,
    string? TranscriptStatus);

/// <summary>
/// One folder of the navigable tree: counters of its own level only, the children are loaded on
/// demand when the folder is expanded.
/// </summary>
public sealed record FolderChildRow(
    long Id,
    string? Title,
    long? ParentId,
    int Depth,
    int Position,
    int FolderCount,
    int BookmarkCount);

/// <summary>A folder row prepared for the administration grid.</summary>
public sealed record FolderRow(
    long Id,
    string? Title,
    long DocumentId,
    string? DocumentCode,
    long? ParentId,
    string? ParentTitle,
    int Depth,
    int Position,
    int ChildCount);
