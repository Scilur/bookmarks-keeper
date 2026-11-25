using BookmarksReader.Services;

namespace BookmarksReader.API.Endpoints;

/// <summary>Start, stop and status of the background jobs.</summary>
public static class JobEndpoints
{
    public static void MapJobEndpoints(this WebApplication app)
    {
        app.MapGet("/api/jobs", (DescriptionJobService jobs) => Results.Ok(jobs.GetStatus()));

        app.MapPost("/api/jobs/descriptions/start", (DescriptionJobService jobs) =>
            jobs.Start()
                ? Results.Ok(jobs.GetStatus())
                : Results.Conflict(new { error = "The description job is already running." }));

        app.MapPost("/api/jobs/descriptions/stop", (DescriptionJobService jobs) =>
            jobs.Stop()
                ? Results.Accepted(value: jobs.GetStatus())
                : Results.Conflict(new { error = "The description job is not running." }));
    }
}
