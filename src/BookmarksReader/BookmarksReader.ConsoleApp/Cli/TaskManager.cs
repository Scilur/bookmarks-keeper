using BookmarksReader.DAL.Storage;
using BookmarksReader.ConsoleApp.Tasks;

namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>
/// Entry point of the application logic: resolves the command, parses its arguments and runs the
/// matching task. The class itself knows nothing about the console — it works through
/// <see cref="IUserInterface"/>.
/// </summary>
public sealed class TaskManager
{
    private const string DefaultDatabaseFileName = "bookmarks.db";

    private readonly IUserInterface _userInterface;
    private readonly IReadOnlyList<ITask> _tasks;

    /// <summary>Creates the manager with the built-in command set.</summary>
    public TaskManager(IUserInterface userInterface)
        : this(userInterface, new ITask[]
        {
            new ImportTask(),
            new CleanTask(),
            new CollectDescriptionTask(),
            new StatisticsTask(),
        })
    {
    }

    /// <summary>Creates the manager with a custom command set, which is convenient for tests.</summary>
    public TaskManager(IUserInterface userInterface, IEnumerable<ITask> tasks)
    {
        ArgumentNullException.ThrowIfNull(userInterface);
        ArgumentNullException.ThrowIfNull(tasks);

        _userInterface = userInterface;
        _tasks = tasks.ToList();
    }

    /// <summary>Runs the command line and returns a process exit code.</summary>
    public int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Length == 0)
        {
            PrintUsage();
            return ExitCodes.UsageError;
        }

        var task = ResolveTask(args[0]);
        if (task is null)
        {
            _userInterface.WriteError($"Unknown command: {args[0]}");
            PrintUsage();
            return ExitCodes.UsageError;
        }

        var arguments = args.Skip(1).ToArray();
        if (!CommandLineParser.TryParse(arguments, task.SupportedOptions, out var command, out var error))
        {
            if (!string.IsNullOrEmpty(error))
            {
                _userInterface.WriteError(error);
            }

            PrintUsage();
            return ExitCodes.UsageError;
        }

        var databasePath = ResolveDatabasePath(command);
        var store = new SqliteBookmarkStore(databasePath);

        return task.Execute(new TaskContext(_userInterface, command.Positionals, command.Options, databasePath, store));
    }

    private ITask? ResolveTask(string name) =>
        _tasks.FirstOrDefault(task => string.Equals(task.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string ResolveDatabasePath(ParsedCommand command) =>
        command.Options.TryGetValue(CommandLineParser.DatabaseOption, out var path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(DefaultDatabaseFileName);

    private void PrintUsage()
    {
        _userInterface.WriteLine("Usage:");

        foreach (var task in _tasks)
        {
            _userInterface.WriteLine($"  BookmarksReader {task.Usage}");
        }

        _userInterface.WriteLine();

        var width = _tasks.Max(task => task.Name.Length) + 2;

        foreach (var task in _tasks)
        {
            _userInterface.WriteLine($"  {task.Name.PadRight(width)}{task.Description}");
        }

        _userInterface.WriteLine($"  {CommandLineParser.DatabaseOption.PadRight(width)}path to the SQLite database (default: {DefaultDatabaseFileName} in the current directory)");
    }
}
