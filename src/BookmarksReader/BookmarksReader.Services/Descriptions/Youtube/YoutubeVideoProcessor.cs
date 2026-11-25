using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>
/// Describes individual YouTube videos through the YouTube Data API v3.
/// </summary>
/// <remarks>
/// The processor is selected by <see cref="CanProcess"/> for links that contain a single video id;
/// <see cref="Process"/> calls <c>videos.list</c> with the <c>snippet</c>, <c>contentDetails</c> and
/// <c>statistics</c> parts and serializes everything it receives together with the extracted fields.
/// The API key is read from the <c>YOUTUBE_API_KEY</c> environment variable.
/// </remarks>
public sealed class YoutubeVideoProcessor : ILinkProcessor
{
    /// <summary>Environment variable that holds the YouTube Data API key.</summary>
    public const string ApiKeyEnvironmentVariable = "YOUTUBE_API_KEY";

    private const string ApiEndpoint = "https://www.googleapis.com/youtube/v3/videos";
    private const string ApiParts = "snippet,contentDetails,statistics";

    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly HttpClient _httpClient;
    private readonly string? _apiKey;

    /// <summary>Creates the processor with the API key taken from the environment.</summary>
    public YoutubeVideoProcessor()
        : this(Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable))
    {
    }

    /// <summary>Creates the processor with an explicit API key and an optional HTTP client.</summary>
    public YoutubeVideoProcessor(string? apiKey, HttpClient? httpClient = null)
    {
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public bool CanProcess(string url) => YoutubeUrlParser.TryGetVideoId(url, out _);

    public LinkProcessingResult Process(string url)
    {
        if (!YoutubeUrlParser.TryGetVideoId(url, out var videoId))
        {
            return LinkProcessingResult.Failed("The URL does not point to a single YouTube video.");
        }

        if (_apiKey is null)
        {
            return LinkProcessingResult.Failed(
                $"The YouTube API key is not configured. Set the {ApiKeyEnvironmentVariable} environment variable.");
        }

        var requestUri = $"{ApiEndpoint}?part={Uri.EscapeDataString(ApiParts)}" +
                         $"&id={Uri.EscapeDataString(videoId)}" +
                         $"&key={Uri.EscapeDataString(_apiKey)}";

        string payload;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Accept.ParseAdd("application/json");

            using var response = _httpClient.Send(request);
            payload = ReadBody(response);

            if (!response.IsSuccessStatusCode)
            {
                return LinkProcessingResult.Failed(
                    ExtractErrorMessage(payload)
                    ?? $"The YouTube API returned {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return LinkProcessingResult.Failed($"The YouTube API request failed: {exception.Message}");
        }

        return BuildResult(videoId, url, payload);
    }

    private static LinkProcessingResult BuildResult(string videoId, string sourceUrl, string payload)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException exception)
        {
            return LinkProcessingResult.Failed($"The YouTube API returned invalid JSON: {exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out _))
            {
                return LinkProcessingResult.Failed(ExtractErrorMessage(payload) ?? "The YouTube API returned an error.");
            }

            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array ||
                items.GetArrayLength() == 0)
            {
                return LinkProcessingResult.Failed(
                    "YouTube returned no data for this video; it may be private, deleted or restricted.");
            }

            var item = items[0];
            var snippet = GetObject(item, "snippet");
            var contentDetails = GetObject(item, "contentDetails");
            var statistics = GetObject(item, "statistics");

            var description = new YoutubeVideoDescription(
                VideoId: videoId,
                SourceUrl: sourceUrl,
                RetrievedAt: DateTimeOffset.UtcNow,
                Title: GetString(snippet, "title"),
                Description: GetString(snippet, "description"),
                ChannelId: GetString(snippet, "channelId"),
                ChannelTitle: GetString(snippet, "channelTitle"),
                PublishedAt: GetDateTimeOffset(snippet, "publishedAt"),
                Duration: GetString(contentDetails, "duration"),
                ViewCount: GetInt64(statistics, "viewCount"),
                LikeCount: GetInt64(statistics, "likeCount"),
                CommentCount: GetInt64(statistics, "commentCount"),
                Tags: GetStringArray(snippet, "tags"),
                ApiResponse: root.Clone());

            return new LinkProcessingResult(true, JsonSerializer.Serialize(description, SerializerOptions), null);
        }
    }

    private static string ReadBody(HttpResponseMessage response)
    {
        using var stream = response.Content.ReadAsStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string? ExtractErrorMessage(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("message", out var message) &&
                message.ValueKind == JsonValueKind.String)
            {
                return message.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static JsonElement? GetObject(JsonElement parent, string property) =>
        parent.ValueKind == JsonValueKind.Object &&
        parent.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    private static bool TryGetElement(JsonElement? parent, string property, out JsonElement value)
    {
        value = default;

        return parent is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(property, out value);
    }

    private static string? GetString(JsonElement? parent, string property) =>
        TryGetElement(parent, property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? GetInt64(JsonElement? parent, string property)
    {
        if (!TryGetElement(parent, property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String &&
               long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset? GetDateTimeOffset(JsonElement? parent, string property) =>
        TryGetElement(parent, property, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    private static IReadOnlyList<string>? GetStringArray(JsonElement? parent, string property)
    {
        if (!TryGetElement(parent, property, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var items = new List<string>();
        foreach (var element in value.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.String)
            {
                items.Add(element.GetString()!);
            }
        }

        return items.Count == 0 ? null : items;
    }
}
