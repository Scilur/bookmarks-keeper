namespace BookmarksReader.DAL.Bookmarks;

/// <summary>Kind of a YouTube link recognised by <see cref="YoutubeUrlParser"/>.</summary>
public enum YoutubeUrlKind
{
    /// <summary>Not a YouTube video, playlist or channel link.</summary>
    None,

    /// <summary>A single video.</summary>
    Video,

    /// <summary>A playlist page.</summary>
    Playlist,

    /// <summary>A channel page.</summary>
    Channel,
}

/// <summary>
/// Recognises links to a single YouTube video and extracts its identifier.
/// Supported forms: <c>watch?v=</c>, <c>youtu.be/</c>, <c>/shorts/</c>, <c>/embed/</c>, <c>/live/</c>, <c>/v/</c>
/// on youtube.com, m.youtube.com, music.youtube.com and youtube-nocookie.com.
/// </summary>
public static class YoutubeUrlParser
{
    private const int VideoIdLength = 11;

    private static readonly string[] YoutubeHosts =
    {
        "youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtube-nocookie.com",
    };

    /// <summary>
    /// Tells whether the link is a single video, a playlist, a channel page or none of them.
    /// Everything that is not recognised here is handled as a plain HTML page.
    /// </summary>
    public static YoutubeUrlKind Classify(string? url)
    {
        if (TryGetVideoId(url, out _))
        {
            return YoutubeUrlKind.Video;
        }

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return YoutubeUrlKind.None;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return YoutubeUrlKind.None;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        if (!YoutubeHosts.Contains(host))
        {
            return YoutubeUrlKind.None;
        }

        var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        // A watch link without a video id but with a list is a playlist page; with a video id
        // TryGetVideoId has already answered Video above.
        if (segments.Length > 0 &&
            (segments[0].Equals("playlist", StringComparison.OrdinalIgnoreCase) ||
             segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(GetQueryValue(uri, "list")))
        {
            return YoutubeUrlKind.Playlist;
        }

        if (segments.Length > 0)
        {
            // Modern handles: /@name, /@name/videos, ...
            if (segments[0].Length > 1 && segments[0][0] == '@')
            {
                return YoutubeUrlKind.Channel;
            }

            // Legacy channel forms: /channel/UC..., /c/Name, /user/Name.
            if (segments.Length >= 2 && segments[0].ToLowerInvariant() is "channel" or "c" or "user")
            {
                return YoutubeUrlKind.Channel;
            }
        }

        return YoutubeUrlKind.None;
    }

    /// <summary>Extracts the video identifier; returns <see langword="false"/> for anything that is not a single video.</summary>
    public static bool TryGetVideoId(string? url, out string videoId)
    {
        videoId = string.Empty;

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        string? candidate = null;

        if (host == "youtu.be")
        {
            candidate = GetSegment(uri.AbsolutePath, 0);
        }
        else if (YoutubeHosts.Contains(host))
        {
            candidate = GetQueryValue(uri, "v");

            if (candidate is null)
            {
                var segments = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (segments.Length >= 2 && segments[0].ToLowerInvariant() is "shorts" or "embed" or "live" or "v")
                {
                    candidate = segments[1];
                }
            }
        }

        if (candidate is null || !IsValidVideoId(candidate))
        {
            return false;
        }

        videoId = candidate;
        return true;
    }

    private static bool IsValidVideoId(string value)
    {
        if (value.Length != VideoIdLength)
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetSegment(string path, int index)
    {
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return index < segments.Length ? segments[index] : null;
    }

    private static string? GetQueryValue(Uri uri, string name)
    {
        var query = uri.Query;
        if (query.Length <= 1)
        {
            return null;
        }

        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var key = separator < 0 ? pair : pair[..separator];

            if (!key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = separator < 0 ? string.Empty : pair[(separator + 1)..];
            return Uri.UnescapeDataString(value.Replace('+', ' '));
        }

        return null;
    }
}
