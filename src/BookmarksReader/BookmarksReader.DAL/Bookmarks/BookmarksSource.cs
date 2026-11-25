namespace BookmarksReader.DAL.Bookmarks;

/// <summary>
/// Metadata about the file a <see cref="BookmarksData"/> model was read from.
/// </summary>
/// <param name="Path">Full path to the source file.</param>
/// <param name="Name">File name without the directory.</param>
/// <param name="LengthBytes">File size in bytes.</param>
/// <param name="Sha256">SHA-256 of the file contents, as uppercase hex.</param>
public sealed record BookmarksSource(
    string Path,
    string Name,
    long LengthBytes,
    string Sha256);
