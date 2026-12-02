using ged_banque.Cli;
using Serilog;
using Serilog.Formatting.Compact;

namespace ged_banque.Infrastructure;

/// <summary>
/// The logger of last resort: when the host cannot even start, the cause must still reach a file and the Event Log
/// (nobody watches a console under IIS). It is local (never the global logger) and does not depend on the host.
/// </summary>
public static class StartupLog
{
    /// <param name="configuredFolder">Value of Journalisation:Dossier (read by Program), empty or a template marker = next to the application.</param>
    /// <param name="eventLog">Journalisation:EventLog (true by default; false only in tests of the refusal itself).</param>
    public static void Fatal(Exception exception, string? configuredFolder, bool eventLog)
    {
        var folder = string.IsNullOrWhiteSpace(configuredFolder) || configuredFolder.Contains(Options.StartupConfigurationValidator.Placeholder, StringComparison.Ordinal)
            ? Path.Combine(AppContext.BaseDirectory, "logs")
            : configuredFolder;

        try
        {
            var settings = new LoggerConfiguration()
                .WriteTo.File(new CompactJsonFormatter(), Path.Combine(folder, "startup-.json"),
                    rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30, shared: true);

            if (OperatingSystem.IsWindows() && eventLog)
                settings.WriteTo.EventLog(AdminHost.EventLogSource, manageEventSource: false);

            using var logger = settings.CreateLogger();
            logger.Fatal(exception, "The application could not start.");
        }
        catch
        {
            // Last resort of the last resort: never replace the original failure by a logging failure.
        }
    }
}
