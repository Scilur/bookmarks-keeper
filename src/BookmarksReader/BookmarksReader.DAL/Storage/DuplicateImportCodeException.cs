namespace BookmarksReader.DAL.Storage;

/// <summary>
/// Thrown when an import with the requested code already exists in the database.
/// </summary>
public sealed class DuplicateImportCodeException : InvalidOperationException
{
    public DuplicateImportCodeException(string code, long existingDocumentId)
        : base($"An import with code \"{code}\" already exists (document #{existingDocumentId}).")
    {
        Code = code;
        ExistingDocumentId = existingDocumentId;
    }

    /// <summary>The code that is already taken.</summary>
    public string Code { get; }

    /// <summary>Identifier of the document that already uses the code.</summary>
    public long ExistingDocumentId { get; }
}
