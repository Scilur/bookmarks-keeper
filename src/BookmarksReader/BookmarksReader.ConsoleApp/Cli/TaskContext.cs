using BookmarksReader.DAL.Storage;

namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>
/// Everything a task needs to do its job: user interaction, parsed values, the database path and
/// the storage the services work with.
/// </summary>
public sealed class TaskContext
{
    public TaskContext(
        IUserInterface userInterface,
        IReadOnlyList<string> positionals,
        IReadOnlyDictionary<string, string> options,
        string databasePath,
        IBookmarkStore store)
    {
        ArgumentNullException.ThrowIfNull(userInterface);
        ArgumentNullException.ThrowIfNull(positionals);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(store);

        UserInterface = userInterface;
        Positionals = positionals;
        Options = options;
        DatabasePath = databasePath;
        Store = store;
    }

    /// <summary>Console-agnostic input and output.</summary>
    public IUserInterface UserInterface { get; }

    /// <summary>Values that are not options, in their original order.</summary>
    public IReadOnlyList<string> Positionals { get; }

    /// <summary>Parsed option values, including the global <c>-database</c> when it was passed.</summary>
    public IReadOnlyDictionary<string, string> Options { get; }

    /// <summary>Full path to the database the task works with.</summary>
    public string DatabasePath { get; }

    /// <summary>Storage shared by the services, opened for the database above.</summary>
    public IBookmarkStore Store { get; }
}
