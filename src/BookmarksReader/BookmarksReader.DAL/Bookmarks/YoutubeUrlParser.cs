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

/// <summary>How a channel URL identifies the channel.</summary>
public enum YoutubeChannelReferenceKind
{
    /// <summary>Modern handle: <c>/@name</c>; the value has no leading <c>@</c>.</summary>
    Handle,

    /// <summary>Channel identifier: <c>/channel/UC...</c>.</summary>
    ChannelId,

    /// <summary>Legacy custom name: <c>/c/Name</c>.</summary>
    CustomName,

    /// <summary>Legacy user name: <c>/user/Name</c>.</summary>
    Username,
}

/// <summary>A channel reference extracted from a channel URL.</summary>
/// <param name="Kind">Which part of the URL identifies the channel.</param>
/// <param name="Value">Handle, channel identifier, custom name or user name.</param>
public sealed record YoutubeChannelReference(YoutubeChannelReferenceKind Kind, string Value);

/// <summary>
/// Recognises links to a single YouTube video, playlist or channel and extracts the identifiers.
/// Supported video forms: <c>watch?v=</c>, <c>youtu.be/</c>, <c>/shorts/</c>, <c>/embed/</c>,
/// <c>/live/</c>, <c>/v/</c> on youtube.com, m.youtube.com, music.youtube.com and
/// youtube-nocookie.com. Playlists are recognised by <c>/playlist?list=</c> and
/// <c>/watch?list=</c> without a video id. Channels are recognised by <c>/@handle</c>,
/// <c>/channel/UC...</c>, <c>/c/Name</c> and <c>/user/Name</c>.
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

        if (!TryGetYoutubeUri(url, out var uri))
        {
            return YoutubeUrlKind.None;
        }

        var segments = GetSegments(uri);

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

        var host = NormalizeHost(uri);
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
                var segments = GetSegments(uri);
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

    /// <summary>
    /// Extracts the playlist identifier from <c>/playlist?list=</c> or <c>/watch?list=</c> links.
    /// </summary>
    public static bool TryGetPlaylistId(string? url, out string playlistId)
    {
        playlistId = string.Empty;

        if (!TryGetYoutubeUri(url, out var uri))
        {
            return false;
        }

        var segments = GetSegments(uri);
        if (segments.Length == 0 ||
            (!segments[0].Equals("playlist", StringComparison.OrdinalIgnoreCase) &&
             !segments[0].Equals("watch", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var list = GetQueryValue(uri, "list");
        if (string.IsNullOrWhiteSpace(list))
        {
            return false;
        }

        playlistId = list;
        return true;
    }

    /// <summary>
    /// Extracts the channel reference from <c>/@handle</c>, <c>/channel/UC...</c>,
    /// <c>/c/Name</c> and <c>/user/Name</c> links.
    /// </summary>
    public static bool TryGetChannelReference(string? url, out YoutubeChannelReference reference)
    {
        reference = null!;

        if (!TryGetYoutubeUri(url, out var uri))
        {
            return false;
        }

        var segments = GetSegments(uri);
        if (segments.Length == 0)
        {
            return false;
        }

        if (segments[0].Length > 1 && segments[0][0] == '@')
        {
            var handle = Uri.UnescapeDataString(segments[0][1..]);
            if (handle.Length == 0)
            {
                return false;
            }

            reference = new YoutubeChannelReference(YoutubeChannelReferenceKind.Handle, handle);
            return true;
        }

        if (segments.Length >= 2)
        {
            var value = Uri.UnescapeDataString(segments[1]);
            if (value.Length == 0)
            {
                return false;
            }

            var kind = segments[0].ToLowerInvariant() switch
            {
                "channel" => (YoutubeChannelReferenceKind?)YoutubeChannelReferenceKind.ChannelId,
                "c" => YoutubeChannelReferenceKind.CustomName,
                "user" => YoutubeChannelReferenceKind.Username,
                _ => null,
            };

            if (kind is not null)
            {
                reference = new YoutubeChannelReference(kind.Value, value);
                return true;
            }
        }

        return false;
    }

    /// <summary>Canonical watch URL for a video identifier.</summary>
    public static string BuildWatchUrl(string videoId) =>
        $"https://www.youtube.com/watch?v={Uri.EscapeDataString(videoId)}";

    /// <summary>Checks that a string has the shape of a YouTube video identifier (11 letters, digits, <c>-</c> or <c>_</c>).</summary>
    public static bool IsValidVideoId(string? value)
    {
        if (value is null || value.Length != VideoIdLength)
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

    private static bool TryGetYoutubeUri(string? url, out Uri uri)
    {
        uri = null!;

        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (!YoutubeHosts.Contains(NormalizeHost(parsed)))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private static string NormalizeHost(Uri uri)
    {
        var host = uri.Host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private static string[] GetSegments(Uri uri) =>
        uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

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
