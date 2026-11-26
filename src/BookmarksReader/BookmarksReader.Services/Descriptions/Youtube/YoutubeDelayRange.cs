namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>Pause applied after one request to the YouTube API.</summary>
/// <param name="Min">Shortest pause.</param>
/// <param name="Max">Longest pause.</param>
public sealed record YoutubeDelayRange(TimeSpan Min, TimeSpan Max);
