namespace BookmarksReader.DAL.Storage;

/// <summary>Which part of the exchangeable metadata a document carries or an import applies.</summary>
public enum MetadataPart
{
    /// <summary>Descriptions and transcripts together, as one backup document.</summary>
    All = 0,

    /// <summary>Collected descriptions only, keyed by URL.</summary>
    Descriptions = 1,

    /// <summary>Collected transcripts only, keyed by video id.</summary>
    Transcripts = 2,
}
