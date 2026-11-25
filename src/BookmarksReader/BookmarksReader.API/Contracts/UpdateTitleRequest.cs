namespace BookmarksReader.API.Contracts;

/// <summary>Body of the bookmark and folder rename endpoints.</summary>
/// <param name="Title">New title; the URL of a bookmark is not editable.</param>
public sealed record UpdateTitleRequest(string? Title);
