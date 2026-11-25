using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services;

/// <summary>Deletes imported data.</summary>
public sealed class CleanService
{
    private readonly IBookmarkStore _store;

    public CleanService(IBookmarkStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Finds an import by its code.</summary>
    public StoredDocument? Find(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return _store.GetDocumentByCode(code);
    }

    /// <summary>Deletes one import and all of its nodes; returns <see langword="false"/> when the code is unknown.</summary>
    public bool Delete(string code)
    {
        var document = Find(code);
        return document is not null && _store.DeleteDocument(document.Id);
    }

    /// <summary>Number of imports and total number of nodes, used before wiping the database.</summary>
    public (int Imports, long Nodes) GetSummary()
    {
        var documents = _store.GetDocuments();
        return (documents.Count, documents.Sum(document => (long)document.NodeCount));
    }

    /// <summary>Deletes every import; returns the number of removed imports.</summary>
    public int DeleteAll() => _store.DeleteAllImports();
}
