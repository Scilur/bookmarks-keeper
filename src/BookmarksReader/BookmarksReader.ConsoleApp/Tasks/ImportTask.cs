using BookmarksReader.ConsoleApp.Cli;
using BookmarksReader.Services;
using BookmarksReader.DAL.Storage;

namespace BookmarksReader.ConsoleApp.Tasks;

/// <summary>
/// Reads a bookmarks JSON file into the object model and stores the result in the database
/// under a unique import code.
/// </summary>
public sealed class ImportTask : ITask
{
    public string Name => "-import";

    public string Usage => "-import <path-to-json> <code> [-database <path-to-db>]";

    public string Description => "path to a bookmarks JSON file and a unique code to store the import under";

    public IReadOnlyCollection<string> SupportedOptions => Array.Empty<string>();

    public int Execute(TaskContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Positionals.Count != 2 ||
            string.IsNullOrWhiteSpace(context.Positionals[0]) ||
            string.IsNullOrWhiteSpace(context.Positionals[1]))
        {
            context.UserInterface.WriteError($"Usage: BookmarksReader {Usage}");
            return ExitCodes.UsageError;
        }

        var inputPath = Path.GetFullPath(context.Positionals[0]);
        var code = context.Positionals[1];

        var service = new ImportService(context.Store);

        long documentId;
        try
        {
            documentId = service.Import(inputPath, code);
        }
        catch (ReservedImportCodeException exception)
        {
            context.UserInterface.WriteError(exception.Message);
            return ExitCodes.UsageError;
        }
        catch (DuplicateImportCodeException exception)
        {
            context.UserInterface.WriteError(exception.Message);
            return ExitCodes.DuplicateImportCode;
        }
        catch (FileNotFoundException)
        {
            context.UserInterface.WriteError($"Bookmarks file not found: {inputPath}");
            return ExitCodes.UsageError;
        }

        var document = context.Store.GetDocument(documentId);

        context.UserInterface.WriteLine($"File:      {inputPath}");
        context.UserInterface.WriteLine($"Database:  {context.DatabasePath}");
        context.UserInterface.WriteLine($"Code:      {code}");
        context.UserInterface.WriteLine($"Document:  #{documentId}, {document?.NodeCount:N0} nodes ({document?.FolderCount:N0} folders, {document?.BookmarkCount:N0} bookmarks)");

        return ExitCodes.Success;
    }
}
