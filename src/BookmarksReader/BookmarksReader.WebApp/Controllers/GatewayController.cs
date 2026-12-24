using System.Text;
using BookmarksReader.WebApp.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookmarksReader.WebApp.Controllers;

/// <summary>
/// Thin proxy between the browser and the BookmarksReader API. Every action forwards one request;
/// no business logic lives here.
/// </summary>
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("gateway")]
public sealed class GatewayController : Controller
{
    private const string MetadataAll = "all";
    private const string MetadataDescriptions = "descriptions";
    private const string MetadataTranscripts = "transcripts";

    private readonly ApiClient _apiClient;

    public GatewayController(ApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    [HttpGet("imports")]
    public async Task<IActionResult> GetImports(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync("api/imports", cancellationToken));

    [HttpGet("imports/{code}/export")]
    public async Task<IActionResult> ExportImport(string code, CancellationToken cancellationToken)
    {
        var result = await _apiClient.GetAsync($"api/imports/{Uri.EscapeDataString(code)}/export", cancellationToken);

        return result.StatusCode == StatusCodes.Status200OK
            ? File(Encoding.UTF8.GetBytes(result.Body), "application/json; charset=utf-8", $"{code}.json")
            : Proxy(result);
    }

    [HttpGet("imports/{code}/bookmarks")]
    public async Task<IActionResult> GetBookmarks(string code, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync(
            $"api/imports/{Uri.EscapeDataString(code)}/bookmarks{Request.QueryString}",
            cancellationToken));

    [HttpGet("imports/{code}/folders/children")]
    public async Task<IActionResult> GetFolderChildren(string code, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync(
            $"api/imports/{Uri.EscapeDataString(code)}/folders/children{Request.QueryString}",
            cancellationToken));

    [HttpGet("imports/{code}/folders")]
    public async Task<IActionResult> GetFolders(string code, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync(
            $"api/imports/{Uri.EscapeDataString(code)}/folders{Request.QueryString}",
            cancellationToken));

    [HttpGet("bookmarks/{id:long}")]
    public async Task<IActionResult> GetBookmark(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/bookmarks/{id}", cancellationToken));

    [HttpGet("bookmarks/{id:long}/transcript")]
    public async Task<IActionResult> GetBookmarkTranscript(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/bookmarks/{id}/transcript", cancellationToken));

    [HttpPut("bookmarks/{id:long}")]
    public async Task<IActionResult> UpdateBookmark(long id, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(cancellationToken);
        return Proxy(await _apiClient.SendJsonAsync(HttpMethod.Put, $"api/bookmarks/{id}", body, cancellationToken));
    }

    [HttpGet("folders/{id:long}")]
    public async Task<IActionResult> GetFolder(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/folders/{id}", cancellationToken));

    [HttpPut("folders/{id:long}")]
    public async Task<IActionResult> UpdateFolder(long id, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(cancellationToken);
        return Proxy(await _apiClient.SendJsonAsync(HttpMethod.Put, $"api/folders/{id}", body, cancellationToken));
    }

    [HttpGet("imports/{code}/descriptions")]
    public async Task<IActionResult> GetDescriptions(string code, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync(
            $"api/imports/{Uri.EscapeDataString(code)}/descriptions{Request.QueryString}",
            cancellationToken));

    [HttpGet("descriptions/{id:long}")]
    public async Task<IActionResult> GetDescription(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/descriptions/{id}", cancellationToken));

    [HttpGet("descriptions/{id:long}/videos")]
    public async Task<IActionResult> GetDescriptionVideos(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/descriptions/{id}/videos", cancellationToken));

    [HttpGet("transcripts/{videoId}")]
    public async Task<IActionResult> GetTranscript(string videoId, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/transcripts/{Uri.EscapeDataString(videoId)}", cancellationToken));
    [HttpDelete("bookmarks/{id:long}")]
    public async Task<IActionResult> DeleteBookmark(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.SendJsonAsync(HttpMethod.Delete, $"api/bookmarks/{id}", json: null, cancellationToken));

    [HttpDelete("folders/{id:long}")]
    public async Task<IActionResult> DeleteFolder(long id, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.SendJsonAsync(HttpMethod.Delete, $"api/folders/{id}", json: null, cancellationToken));

    [HttpDelete("imports/{code}")]
    public async Task<IActionResult> DeleteImport(string code, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.SendJsonAsync(HttpMethod.Delete, $"api/imports/{Uri.EscapeDataString(code)}", json: null, cancellationToken));
    [HttpPost("imports/upload")]
    [RequestSizeLimit(250L * 1024 * 1024)]
    public async Task<IActionResult> Upload(CancellationToken cancellationToken)
    {
        var form = await Request.ReadFormAsync(cancellationToken);
        var file = form.Files.GetFile("file");

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { error = "A bookmarks JSON file is required." });
        }

        var fields = form
            .Where(field => !string.Equals(field.Key, "file", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(field => field.Key, field => field.Value.ToString(), StringComparer.OrdinalIgnoreCase);

        if (!fields.TryGetValue("code", out var code) || string.IsNullOrWhiteSpace(code))
        {
            return BadRequest(new { error = "The import code is required." });
        }

        return Proxy(await _apiClient.UploadAsync("api/imports/upload", file, fields, cancellationToken));
    }

    [HttpGet("metadata/export")]
    public Task<IActionResult> ExportMetadata(CancellationToken cancellationToken) =>
        ExportMetadataAsync(MetadataAll, cancellationToken);

    [HttpGet("metadata/descriptions/export")]
    public Task<IActionResult> ExportDescriptionMetadata(CancellationToken cancellationToken) =>
        ExportMetadataAsync(MetadataDescriptions, cancellationToken);

    [HttpGet("metadata/transcripts/export")]
    public Task<IActionResult> ExportTranscriptMetadata(CancellationToken cancellationToken) =>
        ExportMetadataAsync(MetadataTranscripts, cancellationToken);

    [HttpPost("metadata/import")]
    [RequestSizeLimit(250L * 1024 * 1024)]
    public Task<IActionResult> ImportMetadata(CancellationToken cancellationToken) =>
        ImportMetadataAsync(MetadataAll, cancellationToken);

    [HttpPost("metadata/descriptions/import")]
    [RequestSizeLimit(250L * 1024 * 1024)]
    public Task<IActionResult> ImportDescriptionMetadata(CancellationToken cancellationToken) =>
        ImportMetadataAsync(MetadataDescriptions, cancellationToken);

    [HttpPost("metadata/transcripts/import")]
    [RequestSizeLimit(250L * 1024 * 1024)]
    public Task<IActionResult> ImportTranscriptMetadata(CancellationToken cancellationToken) =>
        ImportMetadataAsync(MetadataTranscripts, cancellationToken);
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync("api/settings", cancellationToken));

    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings(CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(cancellationToken);
        return Proxy(await _apiClient.SendJsonAsync(HttpMethod.Put, "api/settings", body, cancellationToken));
    }

    [HttpGet("statistics")]
    public async Task<IActionResult> GetStatistics(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/statistics{Request.QueryString}", cancellationToken));

    [HttpGet("jobs/types")]
    public async Task<IActionResult> GetJobTypes(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync("api/jobs/types", cancellationToken));

    [HttpGet("jobs")]
    public async Task<IActionResult> GetJobs(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync("api/jobs", cancellationToken));

    [HttpGet("jobs/work")]
    public async Task<IActionResult> GetJobWork(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync("api/jobs/work", cancellationToken));

    [HttpGet("jobs/history")]
    public async Task<IActionResult> GetJobHistory(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.GetAsync($"api/jobs/history{Request.QueryString}", cancellationToken));

    [HttpPost("jobs")]
    public async Task<IActionResult> StartJob(CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(cancellationToken);
        return Proxy(await _apiClient.SendJsonAsync(HttpMethod.Post, "api/jobs", body, cancellationToken));
    }

    [HttpPost("jobs/{runId:long}/stop")]
    public async Task<IActionResult> StopJob(long runId, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.SendJsonAsync(HttpMethod.Post, $"api/jobs/{runId}/stop", json: null, cancellationToken));

    [HttpDelete("jobs/history")]
    public async Task<IActionResult> ClearJobHistory(CancellationToken cancellationToken) =>
        Proxy(await _apiClient.SendJsonAsync(HttpMethod.Delete, "api/jobs/history", json: null, cancellationToken));

    [HttpDelete("jobs/history/{runId:long}")]
    public async Task<IActionResult> DeleteJobRun(long runId, CancellationToken cancellationToken) =>
        Proxy(await _apiClient.SendJsonAsync(HttpMethod.Delete, $"api/jobs/history/{runId}", json: null, cancellationToken));

    /// <summary>Downloads the descriptions, the transcripts or both as a JSON attachment.</summary>
    private async Task<IActionResult> ExportMetadataAsync(string part, CancellationToken cancellationToken)
    {
        var path = part == MetadataAll
            ? "api/metadata/export"
            : $"api/metadata/{part}/export";
        var result = await _apiClient.GetAsync($"{path}{Request.QueryString}", cancellationToken);

        if (result.StatusCode != StatusCodes.Status200OK)
        {
            return Proxy(result);
        }

        var code = Request.Query["code"].ToString();
        var all = string.IsNullOrWhiteSpace(code) || string.Equals(code, "ALL", StringComparison.Ordinal);
        var name = all ? $"{part}-all.json" : $"{part}-{code}.json";

        return File(Encoding.UTF8.GetBytes(result.Body), "application/json; charset=utf-8", name);
    }

    /// <summary>Sends one metadata file to the API, which merges it by collection time.</summary>
    private async Task<IActionResult> ImportMetadataAsync(string part, CancellationToken cancellationToken)
    {
        var form = await Request.ReadFormAsync(cancellationToken);
        var file = form.Files.GetFile("file");

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { error = $"A JSON file with {part} is required." });
        }

        var path = part == MetadataAll
            ? "api/metadata/import"
            : $"api/metadata/{part}/import";

        return Proxy(await _apiClient.UploadAsync(
            path,
            file,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            cancellationToken));
    }

    private async Task<string?> ReadBodyAsync(CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(Request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(body) ? null : body;
    }

    private IActionResult Proxy(ApiResult result) => new ContentResult
    {
        Content = result.Body,
        ContentType = "application/json",
        StatusCode = result.StatusCode,
    };
}
