namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>
/// A single command of the application, for example <c>-import</c> or <c>-clean</c>.
/// New commands are added by implementing this interface and registering the task in
/// <see cref="TaskManager"/>.
/// </summary>
public interface ITask
{
    /// <summary>Command name as typed on the command line, for example <c>-import</c>.</summary>
    string Name { get; }

    /// <summary>Usage line without the executable name.</summary>
    string Usage { get; }

    /// <summary>One-line description shown in the usage output.</summary>
    string Description { get; }

    /// <summary>Additional options the command accepts besides the global <c>-database</c>.</summary>
    IReadOnlyCollection<string> SupportedOptions { get; }

    /// <summary>Runs the command and returns a process exit code.</summary>
    int Execute(TaskContext context);
}
