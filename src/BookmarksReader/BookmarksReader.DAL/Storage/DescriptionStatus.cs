namespace BookmarksReader.DAL.Storage;

/// <summary>Lifecycle states of a description row.</summary>
public static class DescriptionStatus
{
    /// <summary>The description has not been requested yet.</summary>
    public const string NotProcessed = "NotProcessed";

    /// <summary>A provider is currently producing the description.</summary>
    public const string InProcess = "InProcess";

    /// <summary>The result is stored; the row is never processed again.</summary>
    public const string Processed = "Processed";
}
