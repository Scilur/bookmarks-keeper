using BookmarksReader.DAL.Bookmarks;
using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services;

/// <summary>
/// Imports a bookmarks JSON file into the database under a unique code.
/// </summary>
public sealed class ImportService
{
    private readonly IBookmarkStore _store;

    public ImportService(IBookmarkStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Reads the file and stores its contents; returns the document identifier.</summary>
    /// <exception cref="ReservedImportCodeException">The code is reserved for whole-database operations.</exception>
    /// <exception cref="DuplicateImportCodeException">An import with this code already exists.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not valid bookmarks JSON.</exception>
    public long Import(string filePath, string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);

        if (string.Equals(code, ReservedCodes.AllImports, StringComparison.Ordinal))
        {
            throw new ReservedImportCodeException(code);
        }

        using var data = new BookmarksDataReader().Read(filePath);
        return _store.Import(data, code);
    }
}
