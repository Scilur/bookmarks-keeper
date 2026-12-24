using System.Globalization;
using System.Text.Json;

namespace BookmarksReader.Services;

/// <summary>Editable YouTube collection settings.</summary>
/// <param name="DelayMinSeconds">Shortest pause in seconds after an API request.</param>
/// <param name="DelayMaxSeconds">Longest pause in seconds after an API request.</param>
/// <param name="MaxChannelVideos">Maximum number of videos taken from one channel; 0 means no limit.</param>
/// <param name="MaxPlaylistVideos">Maximum number of videos taken from one playlist; 0 means no limit.</param>
public sealed record YoutubeSettings(
    double DelayMinSeconds,
    double DelayMaxSeconds,
    int? MaxChannelVideos = null,
    int? MaxPlaylistVideos = null);

/// <summary>Editable site settings.</summary>
public sealed record AppSettings(YoutubeSettings Youtube);

/// <summary>
/// Stores the editable settings in a JSON file next to the application and keeps the current
/// values in memory. The file is rewritten atomically, so a failed save cannot corrupt it.
/// </summary>
public sealed class SettingsService
{
    /// <summary>Upper bound accepted for both delays, so a typo cannot stop processing for hours.</summary>
    public const double MaxDelaySeconds = 600;

    /// <summary>Default maximum number of videos taken from one channel.</summary>
    public const int DefaultMaxChannelVideos = 500;

    /// <summary>Default maximum number of videos taken from one playlist.</summary>
    public const int DefaultMaxPlaylistVideos = 500;

    /// <summary>Upper bound accepted for both collection limits.</summary>
    public const int MaxCollectionVideos = 100000;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly object _sync = new();
    private readonly AppSettings _defaults;
    private AppSettings _current;

    public SettingsService(string path, AppSettings? defaults = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        Path = System.IO.Path.GetFullPath(path);
        _defaults = Normalize(defaults ?? new AppSettings(new YoutubeSettings(1, 5)));
        _current = Load() ?? _defaults;
    }

    /// <summary>Full path to the JSON file that holds the settings.</summary>
    public string Path { get; }

    /// <summary>Values currently in effect.</summary>
    public AppSettings Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    /// <summary>Replaces the settings and writes them to the file.</summary>
    /// <exception cref="ArgumentException">A value is out of range or the bounds are inverted.</exception>
    public AppSettings Update(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var normalized = Normalize(settings);

        lock (_sync)
        {
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporary = Path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(normalized, SerializerOptions));
            File.Move(temporary, Path, overwrite: true);
            _current = normalized;
        }

        return normalized;
    }

    private AppSettings? Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                return null;
            }

            var parsed = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path), SerializerOptions);
            return parsed is null ? null : Normalize(parsed);
        }
        catch (Exception exception) when (exception is IOException or JsonException or ArgumentException)
        {
            // A broken file must not prevent the application from starting.
            return null;
        }
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        var youtube = settings.Youtube
            ?? throw new ArgumentException("The \"youtube\" section is required.");

        var min = youtube.DelayMinSeconds;
        var max = youtube.DelayMaxSeconds;

        if (double.IsNaN(min) || double.IsInfinity(min) || min < 0)
        {
            throw new ArgumentException("The minimum delay must be a number greater than or equal to 0.");
        }

        if (double.IsNaN(max) || double.IsInfinity(max) || max < min)
        {
            throw new ArgumentException("The maximum delay must be a number greater than or equal to the minimum.");
        }

        if (max > MaxDelaySeconds)
        {
            throw new ArgumentException(
                $"The maximum delay must not exceed {MaxDelaySeconds.ToString("0", CultureInfo.InvariantCulture)} seconds.");
        }

        // Older settings files do not contain the limits; the defaults apply until they are saved.
        var maxChannelVideos = youtube.MaxChannelVideos ?? DefaultMaxChannelVideos;
        var maxPlaylistVideos = youtube.MaxPlaylistVideos ?? DefaultMaxPlaylistVideos;

        if (maxChannelVideos < 0)
        {
            throw new ArgumentException("The channel video limit must be zero or greater (use 0 for no limit).");
        }

        if (maxPlaylistVideos < 0)
        {
            throw new ArgumentException("The playlist video limit must be zero or greater (use 0 for no limit).");
        }

        if (maxChannelVideos > MaxCollectionVideos)
        {
            throw new ArgumentException(
                $"The channel video limit must not exceed {MaxCollectionVideos.ToString("N0", CultureInfo.InvariantCulture)}.");
        }

        if (maxPlaylistVideos > MaxCollectionVideos)
        {
            throw new ArgumentException(
                $"The playlist video limit must not exceed {MaxCollectionVideos.ToString("N0", CultureInfo.InvariantCulture)}.");
        }

        return new AppSettings(new YoutubeSettings(
            Math.Round(min, 3, MidpointRounding.AwayFromZero),
            Math.Round(max, 3, MidpointRounding.AwayFromZero),
            maxChannelVideos,
            maxPlaylistVideos));
    }
}
