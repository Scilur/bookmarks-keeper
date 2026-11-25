namespace BookmarksReader.DAL.Storage;

/// <summary>A record of an imported bookmarks file.</summary>
/// <param name="Id">Identifier of the document in the database.</param>
/// <param name="Code">Unique import code the document was stored under; <see langword="null"/> for legacy rows.</param>
/// <param name="SourcePath">Path to the source file at the time of import.</param>
/// <param name="SourceName">File name.</param>
/// <param name="LengthBytes">Size of the source file.</param>
/// <param name="Sha256">SHA-256 of the source file, used to detect that the source has changed.</param>
/// <param name="RootKind">Root shape: <c>array</c>, <c>roots-object</c> or <c>object</c>.</param>
/// <param name="ImportedAt">Import time (UTC).</param>
/// <param name="NodeCount">Total number of nodes: folders and bookmarks.</param>
/// <param name="FolderCount">Number of folders.</param>
/// <param name="BookmarkCount">Number of bookmarks.</param>
public sealed record StoredDocument(
    long Id,
    string? Code,
    string? SourcePath,
    string? SourceName,
    long? LengthBytes,
    string? Sha256,
    string RootKind,
    DateTimeOffset ImportedAt,
    int NodeCount,
    int FolderCount,
    int BookmarkCount);
