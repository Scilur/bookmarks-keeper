using System.Globalization;
using BookmarksReader.ConsoleApp.Cli;
using BookmarksReader.Services;
using BookmarksReader.DAL.Storage;

namespace BookmarksReader.ConsoleApp.Tasks;

/// <summary>
/// Shows how many links of an import have been described, including the windows around
/// the most recent processed record.
/// </summary>
public sealed class StatisticsTask : ITask
{
    public string Name => "-stat";

    public string Usage => "-stat <code|ALL> [-database <path-to-db>]";

    public string Description => "show link processing statistics for one import, or for all imports with ALL";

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
        var service = new StatisticsService(context.Store);

        if (string.Equals(code, ReservedCodes.AllImports, StringComparison.Ordinal))
        {
            Print(context, $"{ReservedCodes.AllImports} (all imports)", service.GetAll());
            return ExitCodes.Success;
        }

        var report = service.GetForImport(code);
        if (report is null)
        {
            context.UserInterface.WriteLine($"There is no import with code \"{code}\" in the database.");
            return ExitCodes.UsageError;
        }

        Print(context, $"{code} (#{report.Document.Id})", report.Statistics);
        return ExitCodes.Success;
    }

    private static void Print(TaskContext context, string title, ImportStatistics statistics)
    {
        var userInterface = context.UserInterface;

        userInterface.WriteLine($"Import:   {title}");
        userInterface.WriteLine($"Database: {context.DatabasePath}");
        userInterface.WriteLine($"Folders:  {statistics.Folders:N0}");
        userInterface.WriteLine($"Links:    {statistics.Links:N0}");
        userInterface.WriteLine();
        userInterface.WriteLine("All time:");
        userInterface.WriteLine($"  Successful: {statistics.SuccessTotal,8:N0} ({FormatPercent(statistics.SuccessTotal, statistics.Links)})");
        userInterface.WriteLine($"  Failed:     {statistics.FailedTotal,8:N0} ({FormatPercent(statistics.FailedTotal, statistics.Links)})");

        if (statistics.LastProcessedAt is not { } lastProcessedAt)
        {
            userInterface.WriteLine();
            userInterface.WriteLine("No descriptions have been processed yet.");
            return;
        }

        var moment = lastProcessedAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        userInterface.WriteLine();
        userInterface.WriteLine($"Since the last processed record ({moment} UTC):");
        userInterface.WriteLine("  Last 24 hours:");
        userInterface.WriteLine($"    Successful: {statistics.SuccessLast24Hours,6:N0} ({FormatPercent(statistics.SuccessLast24Hours, statistics.Links)})");
        userInterface.WriteLine($"    Failed:     {statistics.FailedLast24Hours,6:N0} ({FormatPercent(statistics.FailedLast24Hours, statistics.Links)})");
        userInterface.WriteLine("  Last hour:");
        userInterface.WriteLine($"    Successful: {statistics.SuccessLastHour,6:N0} ({FormatPercent(statistics.SuccessLastHour, statistics.Links)})");
        userInterface.WriteLine($"    Failed:     {statistics.FailedLastHour,6:N0} ({FormatPercent(statistics.FailedLastHour, statistics.Links)})");
    }

    private static string FormatPercent(long value, long total) =>
        total == 0
            ? "0.0%"
            : (value * 100d / total).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
