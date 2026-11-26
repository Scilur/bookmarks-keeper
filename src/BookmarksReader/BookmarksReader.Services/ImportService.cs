using System.Globalization;
using System.Text.RegularExpressions;
using BookmarksReader.DAL.Bookmarks;
using BookmarksReader.DAL.Storage;

namespace BookmarksReader.Services;

/// <summary>Outcome of an import performed with an automatically adjusted code.</summary>
/// <param name="DocumentId">Identifier of the stored document.</param>
/// <param name="Code">Code the document was actually stored under.</param>
/// <param name="Renamed"><see langword="true"/> when the requested code was taken and a suffix was added.</param>
public sealed record ImportResult(long DocumentId, string Code, bool Renamed);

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
        var documentId = _store.Import(data, code);

        // A new import of the same links gives the previously failed ones another attempt.
        _store.ResetDescriptionsForDocument(documentId, onlyFailed: true);
        return documentId;
    }

    /// <summary>
    /// Reads the file once and stores it under <paramref name="requestedCode"/>. When that code is
    /// already used, the first free code of the form <c>code-001</c>, <c>code-002</c>, … is chosen.
    /// </summary>
    public ImportResult ImportWithUniqueCode(string filePath, string requestedCode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedCode);

        if (string.Equals(requestedCode, ReservedCodes.AllImports, StringComparison.Ordinal))
        {
            throw new ReservedImportCodeException(requestedCode);
        }

        using var data = new BookmarksDataReader().Read(filePath);
        var code = requestedCode;

        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                var documentId = _store.Import(data, code);

                // A new import of the same links gives the previously failed ones another attempt.
                _store.ResetDescriptionsForDocument(documentId, onlyFailed: true);

                return new ImportResult(
                    documentId,
                    code,
                    Renamed: !string.Equals(code, requestedCode, StringComparison.Ordinal));
            }
            catch (DuplicateImportCodeException)
            {
                code = BuildNextImportCode(requestedCode, _store.GetImportCodes());
            }
        }

        throw new InvalidOperationException($"Could not find a free import code for \"{requestedCode}\".");
    }

    /// <summary>Picks <c>code-NNN</c> where NNN is one greater than the largest existing suffix.</summary>
    internal static string BuildNextImportCode(string baseCode, IReadOnlyList<string> existingCodes)
    {
        var existing = new HashSet<string>(existingCodes, StringComparer.Ordinal);

        if (!existing.Contains(baseCode))
        {
            return baseCode;
        }

        var prefix = baseCode + "-";
        var pattern = new Regex("^" + Regex.Escape(prefix) + @"(\d{3,})$", RegexOptions.CultureInvariant);
        var maximum = 0;

        foreach (var code in existing)
        {
            var match = pattern.Match(code);

            if (match.Success &&
                int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
                number > maximum)
            {
                maximum = number;
            }
        }

        return prefix + (maximum + 1).ToString("D3", CultureInfo.InvariantCulture);
    }
}
