using System.Text;
using System.Text.Json;
using BookmarksReader.API.Contracts;
using BookmarksReader.DAL.Storage;
using BookmarksReader.Services;

namespace BookmarksReader.API.Endpoints;

/// <summary>Grid, detail, rename and upload endpoints used by the administration UI.</summary>
public static class ContentEndpoints
{
    public static void MapContentEndpoints(this WebApplication app)
    {
        app.MapGet("/api/imports/{code}/bookmarks", (
            string code,
            int? page,
            int? pageSize,
            string? search,
            long? folderId,
            LibraryService library) =>
        {
            var result = library.GetBookmarks(code, page ?? 1, pageSize ?? 50, search, folderId);
            return result is null
                ? Results.NotFound(new { error = $"There is no import with code \"{code}\"." })
                : Results.Ok(result);
        });

        app.MapGet("/api/bookmarks/{id:long}", (long id, LibraryService library) =>
            library.GetBookmark(id) is { } bookmark
                ? Results.Ok(bookmark)
                : Results.NotFound(new { error = $"There is no bookmark {id}." }));

        app.MapPut("/api/bookmarks/{id:long}", (long id, UpdateTitleRequest request, LibraryService library) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title))
            {
                return Results.BadRequest(new { error = "The title is required." });
            }

            return library.UpdateBookmarkTitle(id, request.Title.Trim())
                ? Results.NoContent()
                : Results.NotFound(new { error = $"There is no bookmark {id}." });
        });

        app.MapGet("/api/imports/{code}/export", (string code, LibraryService library) =>
        {
            var content = library.ExportWithDescriptions(code);

            return content is null
                ? Results.NotFound(new { error = $"There is no import with code \"{code}\"." })
                : Results.File(content, "application/json; charset=utf-8", $"{code}.json");
        });

        app.MapGet("/api/metadata/export", (string? code, MetadataService metadata) =>
            ExportMetadata(code, MetadataPart.All, metadata));

        app.MapGet("/api/metadata/descriptions/export", (string? code, MetadataService metadata) =>
            ExportMetadata(code, MetadataPart.Descriptions, metadata));

        app.MapGet("/api/metadata/transcripts/export", (string? code, MetadataService metadata) =>
            ExportMetadata(code, MetadataPart.Transcripts, metadata));

        app.MapPost("/api/metadata/import", (HttpRequest request, MetadataService metadata) =>
            ImportMetadata(request, MetadataPart.All, metadata));

        app.MapPost("/api/metadata/descriptions/import", (HttpRequest request, MetadataService metadata) =>
            ImportMetadata(request, MetadataPart.Descriptions, metadata));

        app.MapPost("/api/metadata/transcripts/import", (HttpRequest request, MetadataService metadata) =>
            ImportMetadata(request, MetadataPart.Transcripts, metadata));
        app.MapGet("/api/imports/{code}/folders/children", (
            string code,
            long? parentId,
            LibraryService library) =>
        {
            var result = library.GetFolderChildren(code, parentId);
            return result is null
                ? Results.NotFound(new { error = $"There is no import with code \"{code}\"." })
                : Results.Ok(result);
        });

        app.MapGet("/api/imports/{code}/folders", (
            string code,
            int? page,
            int? pageSize,
            string? search,
            LibraryService library) =>
        {
            var result = library.GetFolders(code, page ?? 1, pageSize ?? 50, search);
            return result is null
                ? Results.NotFound(new { error = $"There is no import with code \"{code}\"." })
                : Results.Ok(result);
        });

        app.MapGet("/api/folders/{id:long}", (long id, LibraryService library) =>
            library.GetFolder(id) is { } folder
                ? Results.Ok(folder)
                : Results.NotFound(new { error = $"There is no folder {id}." }));

        app.MapPut("/api/folders/{id:long}", (long id, UpdateTitleRequest request, LibraryService library) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title))
            {
                return Results.BadRequest(new { error = "The title is required." });
            }

            return library.UpdateFolderTitle(id, request.Title.Trim())
                ? Results.NoContent()
                : Results.NotFound(new { error = $"There is no folder {id}." });
        });

        app.MapGet("/api/imports/{code}/descriptions", (
            string code,
            int? page,
            int? pageSize,
            string? search,
            string? status,
            LibraryService library) =>
        {
            var result = library.GetDescriptions(code, page ?? 1, pageSize ?? 50, search, status);
            return result is null
                ? Results.NotFound(new { error = $"There is no import with code \"{code}\"." })
                : Results.Ok(result);
        });

        app.MapGet("/api/descriptions/{id:long}", (long id, LibraryService library) =>
            library.GetDescription(id) is { } description
                ? Results.Ok(description)
                : Results.NotFound(new { error = $"There is no description {id}." }));

        app.MapGet("/api/descriptions/{id:long}/videos", (long id, LibraryService library) =>
            Results.Ok(library.GetDescriptionVideos(id)));
        app.MapDelete("/api/bookmarks/{id:long}", (long id, LibraryService library) =>
            library.DeleteBookmark(id)
                ? Results.NoContent()
                : Results.NotFound(new { error = $"There is no bookmark {id}." }));

        app.MapDelete("/api/folders/{id:long}", (long id, LibraryService library) =>
            library.DeleteFolder(id)
                ? Results.NoContent()
                : Results.NotFound(new { error = $"There is no folder {id}." }));
        app.MapPost("/api/imports/upload", async (HttpRequest request, ImportService service) =>
        {
            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "A multipart/form-data request is required." });
            }

            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            var code = form["code"].ToString();
            var overwrite = bool.TryParse(form["overwrite"], out var overwriteValue) && overwriteValue;
            var overrideCode = bool.TryParse(form["overrideCode"], out var overrideValue) && overrideValue;

            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "A bookmarks JSON file is required." });
            }

            if (string.IsNullOrWhiteSpace(code))
            {
                return Results.BadRequest(new { error = "The import code is required." });
            }

            var path = Path.Combine(Path.GetTempPath(), $"bookmarks-{Guid.NewGuid():N}.json");

            try
            {
                await using (var stream = File.Create(path))
                {
                    await file.CopyToAsync(stream);
                }

                var result = service.ImportFile(path, code, overwrite, overrideCode);
                return Results.Ok(new
                {
                    documentId = result.DocumentId,
                    code = result.Code,
                    renamed = result.Renamed,
                    descriptions = result.Descriptions,
                });
            }
            catch (ImportCodeConflictException exception)
            {
                return Results.Conflict(new
                {
                    error = exception.Message,
                    codeExists = exception.Code,
                    suggestedCode = exception.SuggestedCode,
                });
            }
            catch (DuplicateImportCodeException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
            catch (ReservedImportCodeException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (InvalidDataException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            finally
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                }
            }
        });
    }
    private static IResult ExportMetadata(string? code, MetadataPart part, MetadataService metadata)
    {
        var content = metadata.Export(code, part);

        if (content is null)
        {
            return Results.NotFound(new { error = $"There is no import with code \"{code}\"." });
        }

        return Results.File(
            Encoding.UTF8.GetBytes(content),
            "application/json; charset=utf-8",
            MetadataFileName(code, part));
    }

    private static async Task<IResult> ImportMetadata(
        HttpRequest request,
        MetadataPart part,
        MetadataService metadata)
    {
        if (!request.HasFormContentType)
        {
            return Results.BadRequest(new { error = "A multipart/form-data request is required." });
        }

        var form = await request.ReadFormAsync();
        var file = form.Files.GetFile("file");

        if (file is null || file.Length == 0)
        {
            return Results.BadRequest(new { error = $"A JSON file with {MetadataPartName(part)} is required." });
        }

        await using var stream = file.OpenReadStream();

        try
        {
            return Results.Ok(metadata.Import(stream, part));
        }
        catch (InvalidDataException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "The file is not valid JSON." });
        }
    }

    /// <summary>Lower-case name of the part, used in file names and messages.</summary>
    private static string MetadataPartName(MetadataPart part) => part switch
    {
        MetadataPart.Descriptions => "descriptions",
        MetadataPart.Transcripts => "transcripts",
        _ => "metadata",
    };

    private static string MetadataFileName(string? code, MetadataPart part)
    {
        var all = string.IsNullOrWhiteSpace(code) ||
                  string.Equals(code, ReservedCodes.AllImports, StringComparison.Ordinal);
        var prefix = MetadataPartName(part);

        return all ? $"{prefix}-all.json" : $"{prefix}-{code}.json";
    }
}