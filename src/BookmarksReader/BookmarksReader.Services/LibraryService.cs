using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services;

/// <summary>Read access to the imported bookmarks.</summary>
public sealed class LibraryService
{
    private readonly IBookmarkStore _store;

    public LibraryService(IBookmarkStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>All imported documents, newest first.</summary>
    public IReadOnlyList<StoredDocument> GetImports() => _store.GetDocuments();

    /// <summary>One import by its code, or <see langword="null"/> when it does not exist.</summary>
    public StoredDocument? GetImport(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return _store.GetDocumentByCode(code);
    }

    /// <summary>Page of bookmarks of an import, or <see langword="null"/> when the code is unknown.</summary>
    public PagedResult<BookmarkRow>? GetBookmarks(
        string code,
        int page,
        int pageSize,
        string? search,
        long? folderId = null)
    {
        var document = GetImport(code);
        return document is null ? null : _store.GetBookmarks(document.Id, page, pageSize, search, folderId);
    }

    /// <summary>Direct children of a folder, or the roots when <paramref name="parentId"/> is null.</summary>
    public IReadOnlyList<FolderChildRow>? GetFolderChildren(string code, long? parentId)
    {
        var document = GetImport(code);
        return document is null ? null : _store.GetFolderChildren(document.Id, parentId);
    }

    /// <summary>
    /// Builds the self-contained export of one import: metadata, collected descriptions and the
    /// original bookmark payload. Returns <see langword="null"/> for an unknown code.
    /// </summary>
    public byte[]? ExportWithDescriptions(string code)
    {
        var document = GetImport(code);

        if (document is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        _store.ExportJsonWithDescriptions(document.Id, buffer);
        return buffer.ToArray();
    }

    /// <summary>One bookmark by its identifier.</summary>
    public BookmarkRow? GetBookmark(long bookmarkId) => _store.GetBookmark(bookmarkId);

    /// <summary>Renames a bookmark; the URL stays untouched.</summary>
    public bool UpdateBookmarkTitle(long bookmarkId, string title) => _store.UpdateBookmarkTitle(bookmarkId, title);

    /// <summary>Page of folders of an import, or <see langword="null"/> when the code is unknown.</summary>
    public PagedResult<FolderRow>? GetFolders(string code, int page, int pageSize, string? search)
    {
        var document = GetImport(code);
        return document is null ? null : _store.GetFolders(document.Id, page, pageSize, search);
    }

    /// <summary>One folder by its identifier.</summary>
    public FolderRow? GetFolder(long folderId) => _store.GetFolder(folderId);

    /// <summary>Renames a folder.</summary>
    public bool UpdateFolderTitle(long folderId, string title) => _store.UpdateFolderTitle(folderId, title);
    /// <summary>Page of descriptions linked to an import, or <see langword="null"/> when the code is unknown.</summary>
    public PagedResult<DescriptionRow>? GetDescriptions(string code, int page, int pageSize, string? search, string? status)
    {
        var document = GetImport(code);
        return document is null ? null : _store.GetDescriptions(document.Id, page, pageSize, search, status);
    }

    /// <summary>One description with its stored result.</summary>
    public DescriptionDetail? GetDescription(long descriptionId) => _store.GetDescription(descriptionId);

    /// <summary>Deletes one bookmark; descriptions left without references are removed.</summary>
    public bool DeleteBookmark(long bookmarkId) => _store.DeleteBookmark(bookmarkId);

    /// <summary>Deletes a folder with its subtree; descriptions left without references are removed.</summary>
    public bool DeleteFolder(long folderId) => _store.DeleteFolder(folderId);
}
