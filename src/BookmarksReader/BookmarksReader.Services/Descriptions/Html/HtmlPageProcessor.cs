using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BookmarksReader.DAL.Bookmarks;

namespace BookmarksReader.Services.Descriptions.Html;

/// <summary>Stored description of a plain HTML page.</summary>
/// <param name="SourceUrl">Bookmark URL the content was taken from.</param>
/// <param name="RetrievedAt">Moment the page was fetched.</param>
/// <param name="Title">Text of the page <c>title</c> element, if present.</param>
/// <param name="Keywords">Keywords from the page <c>meta name="keywords"</c> tag, if present.</param>
/// <param name="Html">Page markup without scripts, styles, media and images.</param>
public sealed record HtmlPageDescription(
    string SourceUrl,
    DateTimeOffset RetrievedAt,
    string? Title,
    IReadOnlyList<string>? Keywords,
    string Html);

/// <summary>
/// Describes plain HTML pages: loads the page and stores its title, keywords and cleaned markup.
/// </summary>
/// <remarks>
/// Only links that are not a YouTube video, playlist or channel page are accepted; the YouTube
/// processor and the future playlist and channel processors own those links.
/// </remarks>
public sealed class HtmlPageProcessor : ILinkProcessor
{
    /// <summary>Largest page body accepted, in bytes.</summary>
    public const int MaxResponseBytes = 10 * 1024 * 1024;

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly Regex MetaCharsetPattern = new(
        @"charset\s*=\s*[""']?\s*([A-Za-z0-9._:-]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly HttpClient _httpClient;

    static HtmlPageProcessor()
    {
        // Makes legacy page encodings such as windows-1251 and koi8-r available.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public HtmlPageProcessor()
        : this(null)
    {
    }

    public HtmlPageProcessor(HttpClient? httpClient)
    {
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public bool CanProcess(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        return YoutubeUrlParser.Classify(url) == YoutubeUrlKind.None;
    }

    public LinkProcessingResult Process(string url, CancellationToken cancellationToken = default)
    {
        if (!CanProcess(url))
        {
            return YoutubeUrlParser.Classify(url) != YoutubeUrlKind.None
                ? LinkProcessingResult.Failed("The URL points to YouTube content and is handled by another processor.")
                : LinkProcessingResult.Failed("The URL is not an http(s) page.");
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");

            using var response = _httpClient.Send(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return LinkProcessingResult.Failed(
                    $"The page returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!IsHtmlMediaType(mediaType))
            {
                return LinkProcessingResult.Failed($"The page is not HTML (content type \"{mediaType}\").");
            }

            var body = ReadBody(response, cancellationToken);
            var charset = response.Content.Headers.ContentType?.CharSet;
            var html = Decode(body, charset);
            var content = HtmlPageParser.Parse(html);

            var description = new HtmlPageDescription(
                SourceUrl: url,
                RetrievedAt: DateTimeOffset.UtcNow,
                Title: content.Title,
                Keywords: content.Keywords,
                Html: content.Html);

            return new LinkProcessingResult(true, JsonSerializer.Serialize(description, SerializerOptions), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The run is stopping: no result, the collector returns the row to the queue.
            throw;
        }
        catch (OperationCanceledException)
        {
            return LinkProcessingResult.Failed("The page request timed out.");
        }
        catch (PageTooLargeException exception)
        {
            return LinkProcessingResult.Failed(exception.Message);
        }
        catch (HttpRequestException exception)
        {
            return LinkProcessingResult.Failed($"The page request failed: {exception.Message}");
        }
        catch (Exception exception)
        {
            return LinkProcessingResult.Failed($"The page could not be processed: {exception.Message}");
        }
    }

    private static bool IsHtmlMediaType(string? mediaType) =>
        string.IsNullOrWhiteSpace(mediaType) || mediaType.Contains("html", StringComparison.OrdinalIgnoreCase);

    private static byte[] ReadBody(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is { } length && length > MaxResponseBytes)
        {
            throw new PageTooLargeException();
        }

        using var stream = response.Content.ReadAsStream(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;

        while ((read = stream.ReadAsync(chunk, cancellationToken).GetAwaiter().GetResult()) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new PageTooLargeException();
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string Decode(byte[] bytes, string? charsetHeader)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        var encoding = ResolveEncoding(charsetHeader) ?? ResolveEncoding(DetectMetaCharset(bytes)) ?? Encoding.UTF8;
        return encoding.GetString(bytes);
    }

    private static Encoding? ResolveEncoding(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var cleaned = name.Trim().Trim('"', '\'');

        try
        {
            return Encoding.GetEncoding(cleaned);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string? DetectMetaCharset(byte[] bytes)
    {
        var sample = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        var match = MetaCharsetPattern.Match(sample);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };

        var client = new HttpClient(handler)
        {
            Timeout = RequestTimeout,
        };

        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (compatible; BookmarksReader/1.0)");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept-Language",
            "en-US,en;q=0.8,ru;q=0.7");

        return client;
    }

    private sealed class PageTooLargeException : Exception
    {
        public PageTooLargeException()
            : base($"The page is too large (more than {MaxResponseBytes / (1024 * 1024)} MB).")
        {
        }
    }
}
