using System.Net.Http.Headers;
using System.Text;

namespace BookmarksReader.WebApp.Infrastructure;

/// <summary>Raw response of the API, forwarded to the browser as is.</summary>
/// <param name="StatusCode">HTTP status returned by the API.</param>
/// <param name="Body">Response body, normally JSON.</param>
public sealed record ApiResult(int StatusCode, string Body);

/// <summary>
/// Thin HTTP client for the BookmarksReader API. The bearer token never leaves the server:
/// the browser talks to this web application only.
/// </summary>
public sealed class ApiClient
{
    private readonly HttpClient _httpClient;

    public ApiClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public Task<ApiResult> GetAsync(string path, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, path, json: null, cancellationToken);

    public Task<ApiResult> SendJsonAsync(HttpMethod method, string path, string? json, CancellationToken cancellationToken = default) =>
        SendAsync(method, path, json, cancellationToken);

    /// <summary>
    /// Opens a streaming response and returns it as soon as the headers arrive, so a long-lived
    /// feed is not buffered by the client.
    /// </summary>
    public Task<HttpResponseMessage> OpenStreamAsync(string path, CancellationToken cancellationToken = default) =>
        _httpClient.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    public async Task<ApiResult> UploadAsync(
        string path,
        IFormFile file,
        IReadOnlyDictionary<string, string> fields,
        CancellationToken cancellationToken = default)
    {
        using var content = new MultipartFormDataContent();
        await using var stream = file.OpenReadStream();

        var fileContent = new StreamContent(stream);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(file.ContentType) ? "application/json" : file.ContentType);

        content.Add(fileContent, "file", file.FileName);

        // Every form field is forwarded as is, so flags such as overwrite reach the API.
        foreach (var field in fields)
        {
            content.Add(new StringContent(field.Value, Encoding.UTF8), field.Key);
        }

        using var response = await _httpClient.PostAsync(path, content, cancellationToken);
        return new ApiResult((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private async Task<ApiResult> SendAsync(
        HttpMethod method,
        string path,
        string? json,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);

        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        return new ApiResult((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }
}
