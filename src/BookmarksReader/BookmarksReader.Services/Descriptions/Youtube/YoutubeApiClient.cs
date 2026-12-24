using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BookmarksReader.Services.Descriptions.Youtube;

/// <summary>An error returned by the YouTube Data API or by the request to it.</summary>
public sealed class YoutubeApiException : Exception
{
    public YoutubeApiException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Sends requests to the YouTube Data API v3 on behalf of the link processors.
/// </summary>
/// <remarks>
/// The API key is read from the <c>YOUTUBE_API_KEY</c> environment variable. Every request is
/// followed by a random pause so a long run cannot flood the quota; the pause is skipped only
/// when the run is being stopped. <see cref="Get"/> throws <see cref="YoutubeApiException"/>
/// with a readable message for API errors, network failures and invalid JSON; cancellation is
/// rethrown as <see cref="OperationCanceledException"/>.
/// </remarks>
public sealed class YoutubeApiClient
{
    /// <summary>Environment variable that holds the YouTube Data API key.</summary>
    public const string ApiKeyEnvironmentVariable = "YOUTUBE_API_KEY";

    /// <summary>Shortest pause after an API request.</summary>
    public static readonly TimeSpan DefaultMinDelay = TimeSpan.FromSeconds(1);

    /// <summary>Longest pause after an API request.</summary>
    public static readonly TimeSpan DefaultMaxDelay = TimeSpan.FromSeconds(5);

    private const string ApiBase = "https://www.googleapis.com/youtube/v3/";

    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly HttpClient _httpClient;
    private readonly string? _apiKey;
    private readonly TimeSpan _minDelay;
    private readonly TimeSpan _maxDelay;
    private readonly Func<YoutubeDelayRange>? _delayProvider;

    /// <summary>Creates the client with the API key taken from the environment.</summary>
    public YoutubeApiClient()
        : this(Environment.GetEnvironmentVariable(ApiKeyEnvironmentVariable))
    {
    }

    /// <summary>
    /// Creates the client with an explicit API key, an optional HTTP client and optional bounds
    /// of the random pause that follows every API request (1–5 seconds by default).
    /// </summary>
    public YoutubeApiClient(
        string? apiKey,
        HttpClient? httpClient = null,
        TimeSpan? minDelay = null,
        TimeSpan? maxDelay = null)
    {
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _httpClient = httpClient ?? SharedHttpClient;

        var minimum = minDelay ?? DefaultMinDelay;
        var maximum = maxDelay ?? DefaultMaxDelay;

        _minDelay = minimum < TimeSpan.Zero ? TimeSpan.Zero : minimum;
        _maxDelay = maximum < _minDelay ? _minDelay : maximum;
    }

    /// <summary>
    /// Creates the client whose pause bounds are read from a provider on every request, so
    /// settings edited in the administration UI apply to the next processing without a restart.
    /// </summary>
    public YoutubeApiClient(string? apiKey, HttpClient? httpClient, Func<YoutubeDelayRange> delayProvider)
        : this(apiKey, httpClient)
    {
        ArgumentNullException.ThrowIfNull(delayProvider);
        _delayProvider = delayProvider;
    }

    /// <summary>Whether an API key was supplied.</summary>
    public bool IsConfigured => _apiKey is not null;

    /// <summary>
    /// Calls one resource of the API and returns the root of the JSON response. Parameters with
    /// an empty value are omitted; the key is appended automatically.
    /// </summary>
    /// <exception cref="YoutubeApiException">The API key is missing, the request failed or the response is an error.</exception>
    public JsonElement Get(
        string resource,
        IEnumerable<KeyValuePair<string, string>> query,
        CancellationToken cancellationToken = default)
    {
        if (_apiKey is null)
        {
            throw new YoutubeApiException(
                $"The YouTube API key is not configured. Set the {ApiKeyEnvironmentVariable} environment variable.");
        }

        var parameters = query
            .Where(pair => !string.IsNullOrEmpty(pair.Value))
            .Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}")
            .Append($"key={Uri.EscapeDataString(_apiKey)}");

        var requestUri = $"{ApiBase}{resource}?{string.Join("&", parameters)}";

        string payload;
        var success = false;
        string? failureMessage = null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            request.Headers.Accept.ParseAdd("application/json");

            using var response = _httpClient.Send(request, cancellationToken);
            payload = ReadBody(response);

            if (response.IsSuccessStatusCode)
            {
                success = true;
            }
            else
            {
                failureMessage = ExtractErrorMessage(payload)
                    ?? $"The YouTube API returned {(int)response.StatusCode} ({response.ReasonPhrase}).";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run is stopping: no pause and no result, the collector returns the row to the queue.
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            DelayedFailure(cancellationToken);
            throw new YoutubeApiException($"The YouTube API request failed: {exception.Message}");
        }

        // Space out the calls: a failed response still consumes quota, so the pause applies to it too.
        DelayAfterRequest(cancellationToken);

        if (!success)
        {
            throw new YoutubeApiException(failureMessage ?? "The YouTube API returned an error.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException exception)
        {
            throw new YoutubeApiException($"The YouTube API returned invalid JSON: {exception.Message}");
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out _))
            {
                throw new YoutubeApiException(ExtractErrorMessage(payload) ?? "The YouTube API returned an error.");
            }

            return root.Clone();
        }
    }

    /// <summary>Pause before reporting a failed request, unless the run is stopping.</summary>
    private void DelayedFailure(CancellationToken cancellationToken)
    {
        try
        {
            DelayAfterRequest(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Waits a random time between the configured bounds. Exists so that a burst of links cannot
    /// exceed the API rate limit.
    /// </summary>
    private void DelayAfterRequest(CancellationToken cancellationToken)
    {
        var (minDelay, maxDelay) = GetDelayBounds();
        var spread = maxDelay - minDelay;
        var delay = spread <= TimeSpan.Zero
            ? minDelay
            : minDelay + TimeSpan.FromMilliseconds(Random.Shared.NextDouble() * spread.TotalMilliseconds);

        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        if (cancellationToken.CanBeCanceled)
        {
            if (cancellationToken.WaitHandle.WaitOne(delay))
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return;
        }

        Thread.Sleep(delay);
    }

    private (TimeSpan Min, TimeSpan Max) GetDelayBounds()
    {
        if (_delayProvider is null)
        {
            return (_minDelay, _maxDelay);
        }

        var range = _delayProvider();
        var min = range.Min < TimeSpan.Zero ? TimeSpan.Zero : range.Min;
        var max = range.Max < min ? min : range.Max;
        return (min, max);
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
}
