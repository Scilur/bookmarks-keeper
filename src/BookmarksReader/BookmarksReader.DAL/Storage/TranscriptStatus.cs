namespace BookmarksReader.DAL.Storage;

/// <summary>Outcome of the transcript collection attempt for one video.</summary>
public static class TranscriptStatus
{
    /// <summary>The transcript was captured and stored.</summary>
    public const string Collected = "Collected";

    /// <summary>
    /// The collector reported that no transcript can be obtained. The row is still stored, so the
    /// video leaves the pending queue and the collection progress counts it as handled.
    /// </summary>
    public const string Unavailable = "Unavailable";

    /// <summary>Text prefix the browser extension uses to report a failed attempt.</summary>
    public const string ErrorPrefix = "ERROR:::";
}
