namespace BookmarksReader.Services;

/// <summary>
/// Raised when the code stored inside an imported file is already used by another import. The
/// caller asks the user whether to replace the existing import or to import under another code.
/// </summary>
public sealed class ImportCodeConflictException : Exception
{
    public ImportCodeConflictException(string code, string suggestedCode)
        : base($"Import \"{code}\" already exists.")
    {
        Code = code;
        SuggestedCode = suggestedCode;
    }

    /// <summary>The conflicting code.</summary>
    public string Code { get; }

    /// <summary>A free code of the same family, offered as a default.</summary>
    public string SuggestedCode { get; }
}
