using System.Text.Json;
using BookmarksReader.API.Contracts;
using BookmarksReader.Services;

namespace BookmarksReader.API.Endpoints;

/// <summary>Start, stop, status, live stream and history of the background jobs.</summary>
public static class JobEndpoints
{
    private static readonly JsonSerializerOptions StreamJson = new(JsonSerializerDefaults.Web);

    public static void MapJobEndpoints(this WebApplication app)
    {
        app.MapGet("/api/jobs/types", (JobManager jobs) => Results.Ok(jobs.GetJobTypes()));

        app.MapGet("/api/jobs", (JobManager jobs) => Results.Ok(jobs.GetActiveJobs()));

        app.MapGet("/api/jobs/work", (JobManager jobs) => Results.Ok(jobs.GetWork()));

        app.MapGet("/api/jobs/history", (int? take, JobManager jobs) => Results.Ok(jobs.GetHistory(take ?? 50)));

        app.MapDelete("/api/jobs/history", (JobManager jobs) =>
            Results.Ok(new { deleted = jobs.ClearHistory() }));

        app.MapDelete("/api/jobs/history/{runId:long}", (long runId, JobManager jobs) =>
            jobs.DeleteHistory(runId)
                ? Results.NoContent()
                : Results.NotFound(new { error = $"There is no finished run {runId}." }));

        app.MapPost("/api/jobs", (StartJobRequest request, JobManager jobs) =>
        {
            if (string.IsNullOrWhiteSpace(request.Type))
            {
                return Results.BadRequest(new { error = "The job type is required." });
            }

            try
            {
                return Results.Ok(jobs.Start(request.Type, request.Code, request.Mode));
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (KeyNotFoundException exception)
            {
                return Results.NotFound(new { error = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        app.MapPost("/api/jobs/{runId:long}/stop", (long runId, JobManager jobs) =>
            jobs.Stop(runId)
                ? Results.Accepted(value: new { runId })
                : Results.NotFound(new { error = $"There is no running job {runId}." }));

        app.MapGet("/api/jobs/stream", StreamAsync);
    }

    /// <summary>
    /// Live job feed for the web application: one JSON object per line. Sends the current state at
    /// once, then every change; an empty line is a heartbeat and keeps the connection alive.
    /// </summary>
    private static async Task StreamAsync(HttpContext context, JobManager jobs)
    {
        var cancellationToken = context.RequestAborted;

        context.Response.ContentType = "application/x-ndjson";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers["X-Accel-Buffering"] = "no";

        using var subscription = jobs.Subscribe();

        await WriteAsync(context, "snapshot", jobs.GetActiveJobs(), cancellationToken);

        while (!cancellationToken.IsCancellationRequested)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            wait.CancelAfter(TimeSpan.FromSeconds(15));

            try
            {
                var value = await subscription.Reader.ReadAsync(wait.Token);
                await WriteAsync(context, value.Kind, value.Jobs, cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await context.Response.WriteAsync("\n", cancellationToken);
                await context.Response.Body.FlushAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static async Task WriteAsync(
        HttpContext context,
        string kind,
        IReadOnlyList<JobSnapshot> snapshot,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new { type = kind, jobs = snapshot }, StreamJson);

        await context.Response.WriteAsync(payload + "\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }
}
