using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BookmarksReader.Services.Descriptions;
using BookmarksReader.Services.Descriptions.Html;
using BookmarksReader.Services.Descriptions.Youtube;
using BookmarksReader.Services;
using BookmarksReader.DAL.Storage;
using BookmarksReader.API.Contracts;
using BookmarksReader.API.Endpoints;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 250L * 1024 * 1024);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 250L * 1024 * 1024);

var configuredDatabasePath = Environment.GetEnvironmentVariable("BOOKMARKS_DB");
if (string.IsNullOrWhiteSpace(configuredDatabasePath))
{
    configuredDatabasePath = builder.Configuration["DatabasePath"];
}

var databasePath = Path.GetFullPath(
    string.IsNullOrWhiteSpace(configuredDatabasePath) ? "bookmarks.db" : configuredDatabasePath,
    builder.Environment.ContentRootPath);

var apiToken = Environment.GetEnvironmentVariable("BOOKMARKS_API_TOKEN");
if (string.IsNullOrWhiteSpace(apiToken))
{
    apiToken = builder.Configuration["Api:Token"];
}

var generatedToken = false;

if (string.IsNullOrWhiteSpace(apiToken))
{
    apiToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    generatedToken = true;
}

builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddSingleton<IBookmarkStore>(_ => new SqliteBookmarkStore(databasePath));
builder.Services.AddSingleton<LibraryService>();
builder.Services.AddSingleton<ImportService>();
builder.Services.AddSingleton<CleanService>();
builder.Services.AddSingleton<StatisticsService>();
builder.Services.AddSingleton<TranscriptService>();
builder.Services.AddSingleton<MetadataService>();
var youTubeApiKey = Environment.GetEnvironmentVariable("YOUTUBE_API_KEY");
if (string.IsNullOrWhiteSpace(youTubeApiKey))
{
    youTubeApiKey = builder.Configuration["YouTube:ApiKey"];
}

// Every call to the YouTube API is followed by a random pause; both bounds are configurable.
var youTubeMinDelay = ReadDelaySeconds(
    builder.Configuration["YouTube:DelayMinSeconds"],
    "YOUTUBE_DELAY_MIN_SECONDS",
    YoutubeVideoProcessor.DefaultMinDelay);
var youTubeMaxDelay = ReadDelaySeconds(
    builder.Configuration["YouTube:DelayMaxSeconds"],
    "YOUTUBE_DELAY_MAX_SECONDS",
    YoutubeVideoProcessor.DefaultMaxDelay);
var youTubeMaxChannelVideos = ReadMaxVideos(
    builder.Configuration["YouTube:MaxChannelVideos"],
    "YOUTUBE_MAX_CHANNEL_VIDEOS",
    SettingsService.DefaultMaxChannelVideos);
var youTubeMaxPlaylistVideos = ReadMaxVideos(
    builder.Configuration["YouTube:MaxPlaylistVideos"],
    "YOUTUBE_MAX_PLAYLIST_VIDEOS",
    SettingsService.DefaultMaxPlaylistVideos);

// Editable settings live in their own JSON file; the environment values are only the defaults
// used until the file is saved for the first time.
var settingsPath = Path.GetFullPath(
    string.IsNullOrWhiteSpace(builder.Configuration["Settings:Path"])
        ? "configuration.json"
        : builder.Configuration["Settings:Path"],
    builder.Environment.ContentRootPath);

builder.Services.AddSingleton(_ => new SettingsService(
    settingsPath,
    new AppSettings(new YoutubeSettings(
        youTubeMinDelay.TotalSeconds,
        youTubeMaxDelay.TotalSeconds,
        youTubeMaxChannelVideos,
        youTubeMaxPlaylistVideos))));

builder.Services.AddSingleton<ILinkProcessorFactory>(provider =>
{
    var settings = provider.GetRequiredService<SettingsService>();

    return new LinkProcessorFactory(new ILinkProcessor[]
    {
        new YoutubeVideoProcessor(youTubeApiKey, httpClient: null, delayProvider: () =>
        {
            var youtube = settings.Current.Youtube;
            return new YoutubeDelayRange(
                TimeSpan.FromSeconds(youtube.DelayMinSeconds),
                TimeSpan.FromSeconds(youtube.DelayMaxSeconds));
        }),
        new YoutubeCollectionProcessor(youTubeApiKey, httpClient: null, delayProvider: () =>
        {
            var youtube = settings.Current.Youtube;
            return new YoutubeDelayRange(
                TimeSpan.FromSeconds(youtube.DelayMinSeconds),
                TimeSpan.FromSeconds(youtube.DelayMaxSeconds));
        }, limitProvider: () =>
        {
            var youtube = settings.Current.Youtube;
            return new YoutubeCollectionLimits(
                youtube.MaxChannelVideos ?? SettingsService.DefaultMaxChannelVideos,
                youtube.MaxPlaylistVideos ?? SettingsService.DefaultMaxPlaylistVideos);
        }),
        new HtmlPageProcessor(),
    });
});
builder.Services.AddSingleton<DescriptionCollector>();
builder.Services.AddSingleton<JobEventBus>();
builder.Services.AddSingleton<JobManager>();

var app = builder.Build();

app.Services.GetRequiredService<JobManager>().RecoverInterruptedRuns();

app.Logger.LogInformation("YouTube API key configured: {Configured}", !string.IsNullOrWhiteSpace(youTubeApiKey));
var currentSettings = app.Services.GetRequiredService<SettingsService>();
app.Logger.LogInformation(
    "YouTube request delay: {Min}-{Max} seconds (settings file: {Path})",
    currentSettings.Current.Youtube.DelayMinSeconds,
    currentSettings.Current.Youtube.DelayMaxSeconds,
    currentSettings.Path);
app.Logger.LogInformation(
    "YouTube collection video limits: channel {ChannelLimit}, playlist {PlaylistLimit} (0 = unlimited)",
    currentSettings.Current.Youtube.MaxChannelVideos,
    currentSettings.Current.Youtube.MaxPlaylistVideos);

if (generatedToken)
{
    app.Logger.LogWarning(
        "No API token configured. A temporary token was generated: {Token}. Set BOOKMARKS_API_TOKEN or Api:Token to pin it.",
        apiToken);
}

// Chrome sends a private-network preflight when an extension calls 127.0.0.1; answer it explicitly.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsOptions(context.Request.Method) &&
        context.Request.Headers.ContainsKey("Access-Control-Request-Private-Network"))
    {
        context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
    }

    await next();
});

app.UseCors();

// Everything under /api is protected by the shared token; preflight requests carry no Authorization header.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsOptions(context.Request.Method))
    {
        if (!IsAuthorized(context.Request, apiToken))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "Unauthorized. Send the API token in the \"Authorization: Bearer <token>\" header.",
            });
            return;
        }
    }

    await next();
});

app.MapGet("/", () => Results.Ok(new
{
    service = "BookmarksReader API",
    database = databasePath,
}));

app.MapGet("/api/imports", (LibraryService library) => Results.Ok(library.GetImports()));

app.MapGet("/api/imports/{code}", (string code, LibraryService library) =>
    library.GetImport(code) is { } document
        ? Results.Ok(document)
        : Results.NotFound(new { error = $"There is no import with code \"{code}\"." }));

app.MapPost("/api/imports", (ImportRequest request, ImportService service) =>
{
    if (string.IsNullOrWhiteSpace(request.Path) || string.IsNullOrWhiteSpace(request.Code))
    {
        return Results.BadRequest(new { error = "Both \"path\" and \"code\" are required." });
    }

    try
    {
        var documentId = service.Import(request.Path, request.Code);
        return Results.Ok(new { documentId });
    }
    catch (ReservedImportCodeException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
    catch (DuplicateImportCodeException exception)
    {
        return Results.Conflict(new { error = exception.Message });
    }
    catch (FileNotFoundException)
    {
        return Results.BadRequest(new { error = $"Bookmarks file not found: {request.Path}" });
    }
    catch (InvalidDataException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapDelete("/api/imports", (CleanService clean) => Results.Ok(new { deleted = clean.DeleteAll() }));

app.MapDelete("/api/imports/{code}", (string code, CleanService clean) =>
    clean.Delete(code)
        ? Results.Ok(new { deleted = code })
        : Results.NotFound(new { error = $"There is no import with code \"{code}\"." }));

app.MapPost("/api/descriptions/collect", (DescriptionCollector collector, CancellationToken cancellationToken) =>
    Results.Ok(collector.Collect(cancellationToken)));

app.MapGet("/api/statistics", (string? code, StatisticsService statistics) =>
{
    if (string.IsNullOrWhiteSpace(code) || string.Equals(code, ReservedCodes.AllImports, StringComparison.Ordinal))
    {
        return Results.Ok(statistics.GetAll());
    }

    return statistics.GetForImport(code) is { } report
        ? Results.Ok(report)
        : Results.NotFound(new { error = $"There is no import with code \"{code}\"." });
});

app.MapGet("/api/descriptions/without-transcripts", (
    int? take,
    string? code,
    TranscriptService service) =>
    Results.Ok(service.GetDescriptionsWithoutTranscript(
        take ?? 50,
        string.IsNullOrWhiteSpace(code) ? ReservedCodes.AllImports : code)));

app.MapPost("/api/transcripts", (TranscriptRequest request, TranscriptService service) =>
{
    try
    {
        var submission = new TranscriptSubmission(
            request.Url,
            request.VideoId,
            request.Language,
            request.IsAutoGenerated,
            request.CapturedAt,
            request.Text,
            request.Segments?.GetRawText());

        var receipt = service.Receive(submission);

        return Results.Ok(new
        {
            status = receipt.Created ? "stored" : "updated",
            receipt.VideoId,
            receipt.MatchedBookmarks,
            transcriptStatus = receipt.Status,
        });
    }
    catch (ArgumentException exception)
    {
        return Results.BadRequest(new { error = exception.Message });
    }
});

app.MapGet("/api/bookmarks/{id:long}/transcript", (long id, TranscriptService service) =>
    service.GetForBookmark(id) is { } transcript
        ? Results.Ok(new
        {
            transcript.VideoId,
            transcript.Url,
            transcript.Language,
            transcript.IsAutoGenerated,
            transcript.Text,
            segments = ParseSegments(transcript.SegmentsJson),
            transcript.CapturedAt,
            transcript.Status,
        })
        : Results.NotFound(new { error = $"There is no transcript for bookmark {id}." }));

app.MapGet("/api/transcripts/{videoId}", (string videoId, TranscriptService service) =>
    service.Get(videoId) is { } transcript
        ? Results.Ok(new
        {
            transcript.VideoId,
            transcript.Url,
            transcript.Language,
            transcript.IsAutoGenerated,
            transcript.Text,
            segments = ParseSegments(transcript.SegmentsJson),
            transcript.CapturedAt,
            transcript.Status,
        })
        : Results.NotFound(new { error = $"There is no transcript for video \"{videoId}\"." }));

app.MapContentEndpoints();
app.MapJobEndpoints();
app.MapSettingsEndpoints();

app.Run();

// Reads a delay bound in seconds from the configuration or the environment;
// a missing or invalid value falls back to the default.
static TimeSpan ReadDelaySeconds(string? configured, string environmentVariable, TimeSpan fallback)
{
    var raw = Environment.GetEnvironmentVariable(environmentVariable);
    if (string.IsNullOrWhiteSpace(raw))
    {
        raw = configured;
    }

    return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0
        ? TimeSpan.FromSeconds(seconds)
        : fallback;
}

// Reads the cap on the number of videos taken from one channel or playlist;
// an absent or invalid value falls back to the default, 0 means no limit.
static int ReadMaxVideos(string? configured, string environmentVariable, int fallback)
{
    var raw = Environment.GetEnvironmentVariable(environmentVariable);
    if (string.IsNullOrWhiteSpace(raw))
    {
        raw = configured;
    }

    return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0
        ? value
        : fallback;
}

static JsonElement? ParseSegments(string? json)
{
    if (string.IsNullOrWhiteSpace(json))
    {
        return null;
    }

    using var document = JsonDocument.Parse(json);
    return document.RootElement.Clone();
}

static bool IsAuthorized(HttpRequest request, string token)
{
    if (!request.Headers.TryGetValue("Authorization", out var values))
    {
        return false;
    }

    const string prefix = "Bearer ";
    var header = values.ToString();

    if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var provided = header[prefix.Length..].Trim();
    var expectedBytes = Encoding.UTF8.GetBytes(token);
    var providedBytes = Encoding.UTF8.GetBytes(provided);

    return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
}
