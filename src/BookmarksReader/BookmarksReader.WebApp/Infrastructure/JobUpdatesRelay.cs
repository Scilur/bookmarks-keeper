using System.Text.Json;
using BookmarksReader.WebApp.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace BookmarksReader.WebApp.Infrastructure;

/// <summary>
/// Reads the live job feed of the API and forwards it to the browsers through <see cref="JobsHub"/>.
/// The browser gets a push instead of polling the gateway every couple of seconds.
/// </summary>
public sealed class JobUpdatesRelay : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly ApiClient _apiClient;
    private readonly IHubContext<JobsHub> _hub;
    private readonly ILogger<JobUpdatesRelay> _logger;

    public JobUpdatesRelay(ApiClient apiClient, IHubContext<JobsHub> hub, ILogger<JobUpdatesRelay> logger)
    {
        _apiClient = apiClient;
        _hub = hub;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RelayAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // The API may be restarting; keep the relay alive and reconnect.
                _logger.LogWarning(exception, "The job stream is unavailable; reconnecting");
            }

            try
            {
                await Task.Delay(RetryDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RelayAsync(CancellationToken cancellationToken)
    {
        using var response = await _apiClient.OpenStreamAsync("api/jobs/stream", cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"The job stream returned {(int)response.StatusCode}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        while (!cancellationToken.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;

            if (!root.TryGetProperty("type", out var type) || !root.TryGetProperty("jobs", out var jobs))
            {
                continue;
            }

            var payload = jobs.GetRawText();
            var method = string.Equals(type.GetString(), "history", StringComparison.OrdinalIgnoreCase)
                ? "history"
                : "jobs";

            await _hub.Clients.All.SendAsync(method, payload, cancellationToken);
        }
    }
}
