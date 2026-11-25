namespace BookmarksReader.Services;

/// <summary>Thrown when a reserved code is passed where a single import code is expected.</summary>
public sealed class ReservedImportCodeException : InvalidOperationException
{
    public ReservedImportCodeException(string code)
        : base($"The code \"{code}\" is reserved for wiping the whole database and cannot be used for an import.")
    {
        Code = code;
    }

    /// <summary>The rejected reserved code.</summary>
    public string Code { get; }
}
