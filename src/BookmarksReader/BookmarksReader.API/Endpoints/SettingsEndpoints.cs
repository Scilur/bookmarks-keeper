using BookmarksReader.API.Contracts;
using BookmarksReader.Services;

namespace BookmarksReader.API.Endpoints;

/// <summary>Read and write the editable settings stored in the JSON configuration file.</summary>
public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/settings", (SettingsService settings) =>
            Results.Ok(Snapshot(settings, settings.Current)));

        app.MapPut("/api/settings", (UpdateSettingsRequest request, SettingsService settings) =>
        {
            if (request.Youtube is null)
            {
                return Results.BadRequest(new { error = "The \"youtube\" section is required." });
            }

            try
            {
                var updated = settings.Update(new AppSettings(request.Youtube));
                return Results.Ok(Snapshot(settings, updated));
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    private static object Snapshot(SettingsService service, AppSettings values) => new
    {
        youtube = values.Youtube,
        file = service.Path,
    };
}
