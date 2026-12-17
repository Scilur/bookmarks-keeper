using BookmarksReader.Services;

namespace BookmarksReader.API.Contracts;

/// <summary>Body of the settings update endpoint.</summary>
/// <param name="Youtube">Delay bounds applied after every YouTube API request.</param>
public sealed record UpdateSettingsRequest(YoutubeDelaySettings? Youtube);
