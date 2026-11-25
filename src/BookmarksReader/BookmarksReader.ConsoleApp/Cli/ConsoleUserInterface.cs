namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>The only place where the CLI talks to the real console.</summary>
public sealed class ConsoleUserInterface : IUserInterface
{
    public void Write(string text) => Console.Write(text);

    public void WriteLine(string text = "") => Console.WriteLine(text);

    public void WriteError(string text) => Console.Error.WriteLine(text);

    public string? ReadLine() => Console.ReadLine();
}
