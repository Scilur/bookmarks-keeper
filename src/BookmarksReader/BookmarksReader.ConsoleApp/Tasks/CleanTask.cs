using BookmarksReader.ConsoleApp.Cli;
using BookmarksReader.Services;

namespace BookmarksReader.ConsoleApp.Tasks;

/// <summary>
/// Deletes all data of one import, or of every import when the reserved <c>ALL</c> code is given.
/// Both paths ask for the code to be typed again before anything is removed.
/// </summary>
public sealed class CleanTask : ITask
{
    public string Name => "-clean";

    public string Usage => "-clean <code> [-database <path-to-db>]";

    public string Description => "delete all data of the import with the given code; use ALL to wipe the whole database";

    public IReadOnlyCollection<string> SupportedOptions => Array.Empty<string>();

    public int Execute(TaskContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Positionals.Count != 1 || string.IsNullOrWhiteSpace(context.Positionals[0]))
        {
            context.UserInterface.WriteError($"Usage: BookmarksReader {Usage}");
            return ExitCodes.UsageError;
        }

        var code = context.Positionals[0];
        var service = new CleanService(context.Store);

        return string.Equals(code, ReservedCodes.AllImports, StringComparison.Ordinal)
            ? DeleteAll(context, service)
            : DeleteOne(context, service, code);
    }

    private static int DeleteAll(TaskContext context, CleanService service)
    {
        var userInterface = context.UserInterface;
        var (imports, nodes) = service.GetSummary();

        if (imports == 0)
        {
            userInterface.WriteLine($"The database {context.DatabasePath} contains no imports; nothing to delete.");
            return ExitCodes.Success;
        }

        userInterface.WriteLine($"WARNING: all data will be deleted from {context.DatabasePath}:");
        userInterface.WriteLine($"         {imports:N0} import(s), {nodes:N0} node(s).");
        userInterface.Write($"Type {ReservedCodes.AllImports} again to confirm: ");

        if (!string.Equals(userInterface.ReadLine(), ReservedCodes.AllImports, StringComparison.Ordinal))
        {
            userInterface.WriteLine("Cancelled: the confirmation code does not match.");
            return ExitCodes.UsageError;
        }

        var deletedImports = service.DeleteAll();
        userInterface.WriteLine($"Deleted {deletedImports:N0} import(s). The database is empty now.");
        return ExitCodes.Success;
    }

    private static int DeleteOne(TaskContext context, CleanService service, string code)
    {
        var userInterface = context.UserInterface;
        var existing = service.Find(code);

        if (existing is null)
        {
            userInterface.WriteLine($"There is no import with code \"{code}\" in the database.");
            return ExitCodes.UsageError;
        }

        userInterface.WriteLine($"WARNING: the data of the import \"{code}\" will be deleted from {context.DatabasePath}:");
        userInterface.WriteLine($"         document #{existing.Id}, {existing.NodeCount:N0} node(s), {existing.FolderCount:N0} folder(s), {existing.BookmarkCount:N0} bookmark(s).");
        userInterface.Write($"Type the code \"{code}\" again to confirm: ");

        if (!string.Equals(userInterface.ReadLine(), code, StringComparison.Ordinal))
        {
            userInterface.WriteLine("Cancelled: the code does not match.");
            return ExitCodes.UsageError;
        }

        service.Delete(code);
        userInterface.WriteLine($"Import \"{code}\" deleted.");
        return ExitCodes.Success;
    }
}
