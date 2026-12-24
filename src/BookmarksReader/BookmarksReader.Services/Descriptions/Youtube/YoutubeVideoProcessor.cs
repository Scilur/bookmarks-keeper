using System.Text.Json;
using BookmarksReader.DAL.Bookmarks;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>
/// Describes individual YouTube videos through the YouTube Data API v3.
/// </summary>
/// <remarks>
/// The processor is selected by <see cref="CanProcess"/> for links that contain a single video id;
/// <see cref="Process"/> calls <c>videos.list</c> with the <c>snippet</c>, <c>contentDetails</c> and
/// <c>statistics</c> parts and serializes everything it receives together with the extracted fields.
/// Every call to the API is followed by a random pause between <c>1</c> and <c>5</c> seconds, so a
/// long run cannot flood the quota; the pause is skipped only when the run is being stopped.
/// The API key is read from the <c>YOUTUBE_API_KEY</c> environment variable.
/// </remarks>
public sealed class YoutubeVideoProcessor : ILinkProcessor
{
    /// <summary>Environment variable that holds the YouTube Data API key.</summary>
    public const string ApiKeyEnvironmentVariable = YoutubeApiClient.ApiKeyEnvironmentVariable;

    /// <summary>Shortest pause after an API request.</summary>
    public static readonly TimeSpan DefaultMinDelay = YoutubeApiClient.DefaultMinDelay;

    /// <summary>Longest pause after an API request.</summary>
    public static readonly TimeSpan DefaultMaxDelay = YoutubeApiClient.DefaultMaxDelay;

    private const string ApiParts = "snippet,contentDetails,statistics";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly YoutubeApiClient _client;

    /// <summary>Creates the processor with the API key taken from the environment.</summary>
    public YoutubeVideoProcessor()
        : this(new YoutubeApiClient())
    {
    }

    /// <summary>
    /// Creates the processor with an explicit API key, an optional HTTP client and optional bounds
    /// of the random pause that follows every API request (1–5 seconds by default).
    /// </summary>
    public YoutubeVideoProcessor(
        string? apiKey,
        HttpClient? httpClient = null,
        TimeSpan? minDelay = null,
        TimeSpan? maxDelay = null)
        : this(new YoutubeApiClient(apiKey, httpClient, minDelay, maxDelay))
    {
    }

    /// <summary>
    /// Creates the processor whose pause bounds are read from a provider on every request, so
    /// settings edited in the administration UI apply to the next processing without a restart.
    /// </summary>
    public YoutubeVideoProcessor(string? apiKey, HttpClient? httpClient, Func<YoutubeDelayRange> delayProvider)
        : this(new YoutubeApiClient(apiKey, httpClient, delayProvider))
    {
    }

    private YoutubeVideoProcessor(YoutubeApiClient client)
    {
        _client = client;
    }

    public bool CanProcess(string url) => YoutubeUrlParser.TryGetVideoId(url, out _);

    public LinkProcessingResult Process(string url, CancellationToken cancellationToken = default)
    {
        if (!YoutubeUrlParser.TryGetVideoId(url, out var videoId))
        {
            return LinkProcessingResult.Failed("The URL does not point to a single YouTube video.");
        }

        if (!_client.IsConfigured)
        {
            return LinkProcessingResult.Failed(
                $"The YouTube API key is not configured. Set the {ApiKeyEnvironmentVariable} environment variable.");
        }

        try
        {
            var root = _client.Get(
                "videos",
                new[]
                {
                    new KeyValuePair<string, string>("part", ApiParts),
                    new KeyValuePair<string, string>("id", videoId),
                },
                cancellationToken);

            return BuildResult(videoId, url, root);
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
            return LinkProcessingResult.Failed(exception.Message);
        }
    }

    private static LinkProcessingResult BuildResult(string videoId, string sourceUrl, JsonElement root)
    {
        if (YoutubeJson.GetFirstItem(root) is not { } item)
        {
            return LinkProcessingResult.Failed(
                "YouTube returned no data for this video; it may be private, deleted or restricted.");
        }

        var snippet = YoutubeJson.GetObject(item, "snippet");
        var contentDetails = YoutubeJson.GetObject(item, "contentDetails");
        var statistics = YoutubeJson.GetObject(item, "statistics");

        var description = new YoutubeVideoDescription(
            VideoId: videoId,
            SourceUrl: sourceUrl,
            RetrievedAt: DateTimeOffset.UtcNow,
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

        return new LinkProcessingResult(true, JsonSerializer.Serialize(description, SerializerOptions), null);
    }
}
