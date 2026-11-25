namespace BookmarksReader.API.Contracts;

/// <summary>Body of <c>POST /api/imports</c>.</summary>
/// <param name="Code">Unique import code.</param>
/// <param name="Path">Path to a bookmarks JSON file on the server.</param>
public sealed record ImportRequest(string Code, string Path);
