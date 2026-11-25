using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services;

/// <summary>Statistics of one import together with its document record.</summary>
/// <param name="Document">The import the statistics belong to.</param>
/// <param name="Statistics">Collected counters.</param>
public sealed record StatisticsReport(StoredDocument Document, ImportStatistics Statistics);

/// <summary>Processing statistics of an import or of the whole database.</summary>
public sealed class StatisticsService
{
    private readonly IBookmarkStore _store;

    public StatisticsService(IBookmarkStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Statistics of one import, or <see langword="null"/> when the code is unknown.</summary>
    public StatisticsReport? GetForImport(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        var document = _store.GetDocumentByCode(code);
        return document is null ? null : new StatisticsReport(document, _store.GetStatistics(document.Id));
    }

    /// <summary>Statistics over every import in the database.</summary>
    public ImportStatistics GetAll() => _store.GetStatistics(documentId: null);
}
