namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>
/// Console-agnostic input and output used by the tasks.
/// </summary>
public interface IUserInterface
{
    /// <summary>Writes text without a trailing line break.</summary>
    void Write(string text);

    /// <summary>Writes a line of text.</summary>
    void WriteLine(string text = "");

    /// <summary>Writes an error message.</summary>
    void WriteError(string text);

    /// <summary>Reads one line of user input; <see langword="null"/> when the input has ended.</summary>
    string? ReadLine();
}
