namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>
/// A command line split into positional values and named options, for example
/// <c>-import file.json my-code -database data.db</c>.
/// </summary>
/// <param name="Positionals">Values that are not options, in their original order.</param>
/// <param name="Options">Option values keyed by option name (case-insensitive names).</param>
public sealed record ParsedCommand(
    IReadOnlyList<string> Positionals,
    IReadOnlyDictionary<string, string> Options);

/// <summary>Parses the arguments that follow a command name.</summary>
public static class CommandLineParser
{
    /// <summary>Option available to every command: path to the SQLite database.</summary>
    public const string DatabaseOption = "-database";

    /// <summary>
    /// Splits <paramref name="args"/> (without the command name) into positional values and options.
    /// An argument is treated as an option when it starts with <c>-</c>; every option must be
    /// declared in <paramref name="supportedOptions"/> or be the global <c>-database</c>, and must be
    /// followed by its value.
    /// </summary>
    public static bool TryParse(
        IReadOnlyList<string> args,
        IEnumerable<string> supportedOptions,
        out ParsedCommand command,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(supportedOptions);

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { DatabaseOption };
        foreach (var option in supportedOptions)
        {
            allowed.Add(option);
        }

        var positionals = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        error = null;

        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];

            if (!argument.StartsWith('-'))
            {
                positionals.Add(argument);
                continue;
            }

            if (!allowed.Contains(argument))
            {
                error = $"Unknown option: {argument}";
                command = new ParsedCommand(positionals, options);
                return false;
            }

            if (index + 1 >= args.Count)
            {
                error = $"Missing value for option {argument}.";
                command = new ParsedCommand(positionals, options);
                return false;
            }

            options[argument] = args[++index];
        }

        command = new ParsedCommand(positionals, options);
        return true;
    }
}
