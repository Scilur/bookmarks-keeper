using System.Text.Json;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>
/// Everything collected for one YouTube video: the convenience fields used for display and the
/// untouched API item so no data returned by the service is lost.
/// </summary>
/// <param name="VideoId">Identifier extracted from the link.</param>
/// <param name="SourceUrl">Link that was processed.</param>
/// <param name="RetrievedAt">Moment the API response was received (UTC).</param>
/// <param name="Title">Video title.</param>
/// <param name="Description">Video description text.</param>
/// <param name="ChannelId">Identifier of the channel.</param>
/// <param name="ChannelTitle">Channel name.</param>
/// <param name="PublishedAt">Publication timestamp.</param>
/// <param name="Duration">ISO 8601 duration, for example <c>PT3M33S</c>.</param>
/// <param name="ViewCount">Number of views, if the channel exposes it.</param>
/// <param name="LikeCount">Number of likes, if the channel exposes it.</param>
/// <param name="CommentCount">Number of comments, if the channel exposes it.</param>
/// <param name="Tags">Video tags.</param>
/// <param name="ApiResponse">The complete response returned by the YouTube Data API.</param>
public sealed record YoutubeVideoDescription(
    string VideoId,
    string SourceUrl,
    DateTimeOffset RetrievedAt,
    string? Title,
    string? Description,
    string? ChannelId,
    string? ChannelTitle,
    DateTimeOffset? PublishedAt,
    string? Duration,
    long? ViewCount,
    long? LikeCount,
    long? CommentCount,
    IReadOnlyList<string>? Tags,
    JsonElement ApiResponse);
