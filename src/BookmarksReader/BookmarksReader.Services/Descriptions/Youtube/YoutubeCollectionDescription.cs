using System.Text.Json;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>
/// Summary of one video of a playlist or channel stored inside the collection description.
/// It has the same fields as <see cref="YoutubeVideoDescription"/> without the raw API item,
/// which is kept in the separate child description of the video.
/// </summary>
public sealed record YoutubeCollectionVideo(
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
    IReadOnlyList<string>? Tags);

/// <summary>
/// Description of a YouTube playlist or channel: the collection metadata together with the list
/// of its videos. Each video is also stored in its own child description.
/// </summary>
/// <param name="Kind"><c>playlist</c> or <c>channel</c>.</param>
/// <param name="SourceUrl">Bookmark link that was processed.</param>
/// <param name="RetrievedAt">Moment the collection was collected (UTC).</param>
/// <param name="Title">Playlist title or channel name.</param>
/// <param name="Description">Playlist or channel description.</param>
/// <param name="ChannelId">Identifier of the channel that owns the playlist or the channel itself.</param>
/// <param name="ChannelTitle">Channel name.</param>
/// <param name="PublishedAt">Playlist publication time or channel creation time.</param>
/// <param name="PlaylistId">Playlist identifier; for a channel this is its uploads playlist.</param>
/// <param name="ItemCount">Total number of items reported by the API.</param>
/// <param name="Keywords">Channel keywords from branding settings, when available.</param>
/// <param name="Truncated">Whether the video list was cut at the configured limit.</param>
/// <param name="SkippedCount">Number of playlist items for which the API returned no video.</param>
/// <param name="Videos">Videos in playlist order (newest first for channel uploads).</param>
/// <param name="ApiResponse">The complete metadata response returned by the API.</param>
public sealed record YoutubeCollectionDescription(
    string Kind,
    string SourceUrl,
    DateTimeOffset RetrievedAt,
    string? Title,
    string? Description,
    string? ChannelId,
    string? ChannelTitle,
    DateTimeOffset? PublishedAt,
    string? PlaylistId,
    int? ItemCount,
    IReadOnlyList<string>? Keywords,
    bool Truncated,
    int SkippedCount,
    IReadOnlyList<YoutubeCollectionVideo> Videos,
    JsonElement ApiResponse);
