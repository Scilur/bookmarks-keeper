using System.Text;
using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services;

/// <summary>
/// Exchanges collected descriptions and transcripts as a JSON document. The document keeps the
/// moment every entry was collected, so importing it into another database merges by time instead
/// of overwriting newer rows with older ones.
/// </summary>
public sealed class MetadataService
{
    private readonly IBookmarkStore _store;

    public MetadataService(IBookmarkStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>
    /// Renders the metadata of one import, or of the whole database when <paramref name="code"/>
    /// is empty or <see cref="ReservedCodes.AllImports"/>. The part selects descriptions,
    /// transcripts or both.
    /// </summary>
    /// <returns>The JSON document, or <see langword="null"/> when the import code is unknown.</returns>
    public string? Export(string? code, MetadataPart part)
    {
        long? documentId = null;
        string? importCode = null;

        if (!string.IsNullOrWhiteSpace(code) &&
            !string.Equals(code, ReservedCodes.AllImports, StringComparison.Ordinal))
        {
            var document = _store.GetDocumentByCode(code);

            if (document is null)
            {
                return null;
            }

            documentId = document.Id;
            importCode = document.Code;
        }

        using var buffer = new MemoryStream();
        _store.ExportMetadata(documentId, importCode, part, buffer);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    /// <summary>Merges the sections of a metadata document; the later copy of a row wins.</summary>
    public MetadataImportResult Import(Stream source, MetadataPart part) => _store.ImportMetadata(source, part);
}
