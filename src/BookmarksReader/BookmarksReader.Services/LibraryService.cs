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
}
