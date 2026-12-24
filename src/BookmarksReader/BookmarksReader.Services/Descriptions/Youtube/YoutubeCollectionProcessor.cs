using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BookmarksReader.DAL.Bookmarks;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>
/// Describes a YouTube playlist or channel through the YouTube Data API v3: collects the
/// collection metadata and the list of its videos, then enriches every video with the same
/// fields as a single-video description and exposes them as child results for transcript
/// collection.
/// </summary>
/// <remarks>
/// A playlist is read with <c>playlistItems.list</c>. A channel is resolved with
/// <c>channels.list</c> (<c>forHandle</c>, <c>forUsername</c> or <c>id</c>; <c>/c/Name</c> falls
/// back to <c>search.list</c>) and its uploads playlist is read the same way. Video details come
/// from <c>videos.list</c> in batches of 50. Every request is followed by the configured random
/// pause. The number of videos taken from a channel and from a playlist is limited separately;
/// a limit of 0 removes the cap.
/// </remarks>
/// <summary>Maximum number of videos taken from a channel and from a playlist; 0 means no limit.</summary>
public sealed record YoutubeCollectionLimits(int MaxChannelVideos, int MaxPlaylistVideos);

public sealed class YoutubeCollectionProcessor : ILinkProcessor
{
    /// <summary>Default cap used by the constructors that take one fixed limit.</summary>
    public const int DefaultMaxVideos = 500;

    private const int PageSize = 50;
    private const int VideoBatchSize = 50;
    private const string VideoParts = "snippet,contentDetails,statistics";
    private const string ChannelParts = "snippet,contentDetails,statistics,brandingSettings";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly Regex QuotedKeywordPattern = new(
        "\"([^\"]+)\"",
        RegexOptions.Compiled);

    private readonly YoutubeApiClient _client;
    private readonly Func<YoutubeCollectionLimits>? _limitProvider;
    private readonly int _maxVideos;

    /// <summary>Creates the processor with the API key taken from the environment.</summary>
    public YoutubeCollectionProcessor()
        : this(Environment.GetEnvironmentVariable(YoutubeApiClient.ApiKeyEnvironmentVariable), null, null, null, DefaultMaxVideos)
    {
    }

    /// <summary>
    /// Creates the processor with an explicit API key, an optional HTTP client, optional pause
    /// bounds and an optional cap on the number of videos per collection.
    /// </summary>
    public YoutubeCollectionProcessor(
        string? apiKey,
        HttpClient? httpClient = null,
        TimeSpan? minDelay = null,
        TimeSpan? maxDelay = null,
        int maxVideos = DefaultMaxVideos)
        : this(new YoutubeApiClient(apiKey, httpClient, minDelay, maxDelay), maxVideos)
    {
    }

    /// <summary>
    /// Creates the processor whose pause bounds are read from a provider on every request, so
    /// settings edited in the administration UI apply to the next processing without a restart.
    /// One fixed limit is used for both channels and playlists.
    /// </summary>
    public YoutubeCollectionProcessor(
        string? apiKey,
        HttpClient? httpClient,
        Func<YoutubeDelayRange> delayProvider,
        int maxVideos = DefaultMaxVideos)
        : this(new YoutubeApiClient(apiKey, httpClient, delayProvider), maxVideos)
    {
    }

    /// <summary>
    /// Creates the processor whose pause bounds and channel/playlist limits are read from
    /// providers before each collection, so settings edited in the administration UI apply to the
    /// next processed link without a restart.
    /// </summary>
    public YoutubeCollectionProcessor(
        string? apiKey,
        HttpClient? httpClient,
        Func<YoutubeDelayRange> delayProvider,
        Func<YoutubeCollectionLimits> limitProvider)
        : this(new YoutubeApiClient(apiKey, httpClient, delayProvider), 0, limitProvider)
    {
    }

    private YoutubeCollectionProcessor(
        YoutubeApiClient client,
        int maxVideos,
        Func<YoutubeCollectionLimits>? limitProvider = null)
    {
        _client = client;
        _maxVideos = maxVideos;
        _limitProvider = limitProvider;
    }

    private int GetMaxVideos(bool isChannel)
    {
        if (_limitProvider is null)
        {
            return _maxVideos;
        }

        var limits = _limitProvider();
        return isChannel ? limits.MaxChannelVideos : limits.MaxPlaylistVideos;
    }

    public bool CanProcess(string url) =>
        YoutubeUrlParser.Classify(url) is YoutubeUrlKind.Playlist or YoutubeUrlKind.Channel;

    public LinkProcessingResult Process(string url, CancellationToken cancellationToken = default)
    {
        var kind = YoutubeUrlParser.Classify(url);

        if (kind is not (YoutubeUrlKind.Playlist or YoutubeUrlKind.Channel))
        {
            return LinkProcessingResult.Failed("The URL does not point to a YouTube playlist or channel.");
        }

        if (!_client.IsConfigured)
        {
            return LinkProcessingResult.Failed(
                $"The YouTube API key is not configured. Set the {YoutubeApiClient.ApiKeyEnvironmentVariable} environment variable.");
        }

        try
        {
            var collected = kind == YoutubeUrlKind.Playlist
                ? CollectPlaylist(url, cancellationToken)
                : CollectChannel(url, cancellationToken);

            var descriptionJson = JsonSerializer.Serialize(collected.Description, SerializerOptions);
            var children = collected.Videos
                .Select(video => new LinkProcessingChild(
                    video.SourceUrl,
                    video.VideoId,
                    JsonSerializer.Serialize(video, SerializerOptions)))
                .ToList();

            return new LinkProcessingResult(true, descriptionJson, null, children);
        }
        catch (YoutubeApiException exception)
        {
            return LinkProcessingResult.Failed(exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run is stopping: no result, the collector returns the row to the queue.
            throw;
        }
        catch (Exception exception)
        {
            return LinkProcessingResult.Failed($"The YouTube collection could not be processed: {exception.Message}");
        }
    }

    private CollectedCollection CollectPlaylist(string url, CancellationToken cancellationToken)
    {
        if (!YoutubeUrlParser.TryGetPlaylistId(url, out var playlistId))
        {
            throw new YoutubeApiException("The URL does not point to a YouTube playlist.");
        }

        var metadata = _client.Get(
            "playlists",
            new[]
            {
                new KeyValuePair<string, string>("part", "snippet,contentDetails"),
                new KeyValuePair<string, string>("id", playlistId),
            },
            cancellationToken);

        var item = YoutubeJson.GetFirstItem(metadata)
            ?? throw new YoutubeApiException(
                "YouTube returned no data for this playlist; it may be private, deleted or restricted.");

        var snippet = YoutubeJson.GetObject(item, "snippet");
        var contentDetails = YoutubeJson.GetObject(item, "contentDetails");
        var retrievedAt = DateTimeOffset.UtcNow;

        var maxVideos = GetMaxVideos(isChannel: false);
        var videoIds = CollectVideoIds(playlistId, maxVideos, cancellationToken, out var truncated);
        var (videos, skipped) = FetchVideos(videoIds, retrievedAt, cancellationToken);

        var description = new YoutubeCollectionDescription(
            Kind: "playlist",
            SourceUrl: url,
            RetrievedAt: retrievedAt,
            Title: YoutubeJson.GetString(snippet, "title"),
            Description: YoutubeJson.GetString(snippet, "description"),
            ChannelId: YoutubeJson.GetString(snippet, "channelId"),
            ChannelTitle: YoutubeJson.GetString(snippet, "channelTitle"),
            PublishedAt: YoutubeJson.GetDateTimeOffset(snippet, "publishedAt"),
            PlaylistId: playlistId,
            ItemCount: YoutubeJson.GetInt32(contentDetails, "itemCount"),
            Keywords: null,
            Truncated: truncated,
            SkippedCount: skipped,
            Videos: ToSummaries(videos),
            ApiResponse: metadata);

        return new CollectedCollection(description, videos);
    }

    private CollectedCollection CollectChannel(string url, CancellationToken cancellationToken)
    {
        if (!YoutubeUrlParser.TryGetChannelReference(url, out var reference))
        {
            throw new YoutubeApiException("The URL does not point to a YouTube channel.");
        }

        var metadata = ResolveChannel(reference, cancellationToken);
        var item = YoutubeJson.GetFirstItem(metadata)
            ?? throw new YoutubeApiException(
                "YouTube returned no data for this channel; it may be private, deleted or restricted.");

        var snippet = YoutubeJson.GetObject(item, "snippet");
        var contentDetails = YoutubeJson.GetObject(item, "contentDetails");
        var statistics = YoutubeJson.GetObject(item, "statistics");
        var branding = YoutubeJson.GetObject(item, "brandingSettings");
        var uploadsPlaylistId = YoutubeJson.GetString(
            YoutubeJson.GetObject(contentDetails, "relatedPlaylists"),
            "uploads");

        var retrievedAt = DateTimeOffset.UtcNow;
        var maxVideos = GetMaxVideos(isChannel: true);
        var truncated = false;
        var videoIds = string.IsNullOrWhiteSpace(uploadsPlaylistId)
            ? []
            : CollectVideoIds(uploadsPlaylistId, maxVideos, cancellationToken, out truncated);

        var (videos, skipped) = FetchVideos(videoIds, retrievedAt, cancellationToken);

        var description = new YoutubeCollectionDescription(
            Kind: "channel",
            SourceUrl: url,
            RetrievedAt: retrievedAt,
            Title: YoutubeJson.GetString(snippet, "title"),
            Description: YoutubeJson.GetString(snippet, "description"),
            ChannelId: YoutubeJson.GetString(item, "id"),
            ChannelTitle: YoutubeJson.GetString(snippet, "title"),
            PublishedAt: YoutubeJson.GetDateTimeOffset(snippet, "publishedAt"),
            PlaylistId: uploadsPlaylistId,
            ItemCount: YoutubeJson.GetInt32(statistics, "videoCount"),
            Keywords: ParseKeywords(YoutubeJson.GetString(YoutubeJson.GetObject(branding, "channel"), "keywords")),
            Truncated: truncated,
            SkippedCount: skipped,
            Videos: ToSummaries(videos),
            ApiResponse: metadata);

        return new CollectedCollection(description, videos);
    }

    private JsonElement ResolveChannel(YoutubeChannelReference reference, CancellationToken cancellationToken)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("part", ChannelParts),
        };

        switch (reference.Kind)
        {
            case YoutubeChannelReferenceKind.Handle:
            case YoutubeChannelReferenceKind.CustomName:
                query.Add(new KeyValuePair<string, string>("forHandle", "@" + reference.Value));
                break;
            case YoutubeChannelReferenceKind.ChannelId:
                query.Add(new KeyValuePair<string, string>("id", reference.Value));
                break;
            case YoutubeChannelReferenceKind.Username:
                query.Add(new KeyValuePair<string, string>("forUsername", reference.Value));
                break;
        }

        var root = _client.Get("channels", query, cancellationToken);

        if (YoutubeJson.GetFirstItem(root) is not null ||
            reference.Kind != YoutubeChannelReferenceKind.CustomName)
        {
            return root;
        }

        // Legacy /c/Name URLs are not guaranteed to match the handle; search the channel by name.
        var search = _client.Get(
            "search",
            new[]
            {
                new KeyValuePair<string, string>("part", "snippet"),
                new KeyValuePair<string, string>("type", "channel"),
                new KeyValuePair<string, string>("q", reference.Value),
                new KeyValuePair<string, string>("maxResults", "5"),
            },
            cancellationToken);

        var channelId = FindChannelId(search);
        if (string.IsNullOrWhiteSpace(channelId))
        {
            return root;
        }

        return _client.Get(
            "channels",
            new[]
            {
                new KeyValuePair<string, string>("part", ChannelParts),
                new KeyValuePair<string, string>("id", channelId),
            },
            cancellationToken);
    }

    private static string? FindChannelId(JsonElement searchRoot)
    {
        foreach (var item in YoutubeJson.GetItems(searchRoot))
        {
            var id = YoutubeJson.GetString(YoutubeJson.GetObject(item, "id"), "channelId")
                ?? YoutubeJson.GetString(item, "id")
                ?? YoutubeJson.GetString(YoutubeJson.GetObject(item, "snippet"), "channelId");

            if (!string.IsNullOrWhiteSpace(id))
            {
                return id;
            }
        }

        return null;
    }

    private List<string> CollectVideoIds(
        string playlistId,
        int maxVideos,
        CancellationToken cancellationToken,
        out bool truncated)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        truncated = false;

        string? pageToken = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var query = new List<KeyValuePair<string, string>>
            {
                new("part", "snippet,contentDetails"),
                new("playlistId", playlistId),
                new("maxResults", PageSize.ToString(CultureInfo.InvariantCulture)),
            };

            if (!string.IsNullOrWhiteSpace(pageToken))
            {
                query.Add(new KeyValuePair<string, string>("pageToken", pageToken));
            }

            var root = _client.Get("playlistItems", query, cancellationToken);
            var pageItems = YoutubeJson.GetItems(root).ToList();
            var nextPageToken = YoutubeJson.GetString(root, "nextPageToken");

            for (var index = 0; index < pageItems.Count; index++)
            {
                var videoId = ReadPlaylistItemVideoId(pageItems[index]);
                if (!YoutubeUrlParser.IsValidVideoId(videoId) || !seen.Add(videoId!))
                {
                    continue;
                }

                ids.Add(videoId!);

                if (maxVideos > 0 && ids.Count >= maxVideos)
                {
                    truncated = index + 1 < pageItems.Count || !string.IsNullOrWhiteSpace(nextPageToken);
                    return ids;
                }
            }

            if (string.IsNullOrWhiteSpace(nextPageToken))
            {
                return ids;
            }

            pageToken = nextPageToken;
        }
    }

    private static string? ReadPlaylistItemVideoId(JsonElement item)
    {
        var contentDetails = YoutubeJson.GetObject(item, "contentDetails");
        var videoId = YoutubeJson.GetString(contentDetails, "videoId");

        if (!string.IsNullOrWhiteSpace(videoId))
        {
            return videoId;
        }

        var snippet = YoutubeJson.GetObject(item, "snippet");
        return YoutubeJson.GetString(YoutubeJson.GetObject(snippet, "resourceId"), "videoId");
    }

    private (List<YoutubeVideoDescription> Videos, int Skipped) FetchVideos(
        IReadOnlyList<string> videoIds,
        DateTimeOffset retrievedAt,
        CancellationToken cancellationToken)
    {
        var byId = new Dictionary<string, YoutubeVideoDescription>(StringComparer.Ordinal);

        for (var offset = 0; offset < videoIds.Count; offset += VideoBatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = videoIds.Skip(offset).Take(VideoBatchSize).ToList();
            var root = _client.Get(
                "videos",
                new[]
                {
                    new KeyValuePair<string, string>("part", VideoParts),
                    new KeyValuePair<string, string>("id", string.Join(",", batch)),
                    new KeyValuePair<string, string>("maxResults", VideoBatchSize.ToString(CultureInfo.InvariantCulture)),
                },
                cancellationToken);

            foreach (var item in YoutubeJson.GetItems(root))
            {
                var videoId = YoutubeJson.GetString(item, "id");
                if (!YoutubeUrlParser.IsValidVideoId(videoId))
                {
                    continue;
                }

                byId[videoId!] = BuildVideoDescription(videoId!, YoutubeUrlParser.BuildWatchUrl(videoId!), retrievedAt, item);
            }
        }

        var videos = new List<YoutubeVideoDescription>(videoIds.Count);
        var skipped = 0;

        foreach (var videoId in videoIds)
        {
            if (byId.TryGetValue(videoId, out var video))
            {
                videos.Add(video);
            }
            else
            {
                skipped++;
            }
        }

        return (videos, skipped);
    }

    private static YoutubeVideoDescription BuildVideoDescription(
        string videoId,
        string sourceUrl,
        DateTimeOffset retrievedAt,
        JsonElement item)
    {
        var snippet = YoutubeJson.GetObject(item, "snippet");
        var contentDetails = YoutubeJson.GetObject(item, "contentDetails");
        var statistics = YoutubeJson.GetObject(item, "statistics");

        return new YoutubeVideoDescription(
            VideoId: videoId,
            SourceUrl: sourceUrl,
            RetrievedAt: retrievedAt,
            Title: YoutubeJson.GetString(snippet, "title"),
            Description: YoutubeJson.GetString(snippet, "description"),
            ChannelId: YoutubeJson.GetString(snippet, "channelId"),
            ChannelTitle: YoutubeJson.GetString(snippet, "channelTitle"),
            PublishedAt: YoutubeJson.GetDateTimeOffset(snippet, "publishedAt"),
            Duration: YoutubeJson.GetString(contentDetails, "duration"),
            ViewCount: YoutubeJson.GetInt64(statistics, "viewCount"),
            LikeCount: YoutubeJson.GetInt64(statistics, "likeCount"),
            CommentCount: YoutubeJson.GetInt64(statistics, "commentCount"),
            Tags: YoutubeJson.GetStringArray(snippet, "tags"),
            ApiResponse: item.Clone());
    }

    private static List<YoutubeCollectionVideo> ToSummaries(IReadOnlyList<YoutubeVideoDescription> videos) =>
        videos
            .Select(video => new YoutubeCollectionVideo(
                video.VideoId,
                video.SourceUrl,
                video.RetrievedAt,
                video.Title,
                video.Description,
                video.ChannelId,
                video.ChannelTitle,
                video.PublishedAt,
                video.Duration,
                video.ViewCount,
                video.LikeCount,
                video.CommentCount,
                video.Tags))
            .ToList();

    /// <summary>
    /// Splits the channel keywords string returned by the API; the API writes terms in double
    /// quotes, a plain space-separated string is accepted as a fallback.
    /// </summary>
    private static IReadOnlyList<string>? ParseKeywords(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var matches = QuotedKeywordPattern.Matches(value);
        if (matches.Count > 0)
        {
            var quoted = matches
                .Select(match => match.Groups[1].Value.Trim())
                .Where(keyword => keyword.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return quoted.Count == 0 ? null : quoted;
        }

        var words = value
            .Split(new[] { ' ', ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return words.Count == 0 ? null : words;
    }

    private sealed record CollectedCollection(
        YoutubeCollectionDescription Description,
        IReadOnlyList<YoutubeVideoDescription> Videos);
}
