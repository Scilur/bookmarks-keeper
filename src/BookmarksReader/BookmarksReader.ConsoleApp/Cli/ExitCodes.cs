namespace BookmarksReader.ConsoleApp.Cli;

/// <summary>Process exit codes returned by the application.</summary>
public static class ExitCodes
{
    /// <summary>The operation completed successfully, or there was nothing to do.</summary>
    public const int Success = 0;

    /// <summary>The command line was invalid, the input was missing, or the user cancelled.</summary>
    public const int UsageError = 1;

    /// <summary>An import with the requested code already exists.</summary>
    public const int DuplicateImportCode = 2;
}
