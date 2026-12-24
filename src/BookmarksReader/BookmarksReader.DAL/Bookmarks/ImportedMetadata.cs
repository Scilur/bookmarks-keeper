namespace BookmarksReader.DAL.Bookmarks;

/// <summary>Metadata stored inside an exported file, with the code it was exported from.</summary>
/// <param name="Code">Import code written in the file, if any.</param>
/// <param name="Json">The <c>meta</c> object as is, so unknown fields survive a round trip.</param>
public sealed record ImportedMetadata(string? Code, string Json);
