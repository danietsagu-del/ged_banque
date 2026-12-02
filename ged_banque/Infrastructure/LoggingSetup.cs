using ged_banque.Cli;
using ged_banque.Options;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Hosting;
using Serilog.Extensions.Logging;
using Serilog.Formatting.Compact;

namespace ged_banque.Infrastructure;

/// <summary>
/// Technical logs (plan 3.4): rolling JSON files (kept <see cref="LoggingOptions.RetentionDays"/> days, capped per file), the
/// Windows Event Log for errors only, and a request log WITHOUT the query string (reset links carry their token there).
/// What is never logged: passwords, tokens, reset links, file contents, e-mail bodies; recipients are masked (<see cref="LogMasking"/>).
/// The audit copy outside the database (Audit:MirrorFolder) is a different file with its own retention.
/// </summary>
public static class LoggingSetup
{
    public static IServiceCollection AddAppLogging(this IServiceCollection services, bool isDevelopment)
    {
        services.AddSingleton<Serilog.ILogger>(sp =>
            Create(sp.GetRequiredService<IOptions<LoggingOptions>>().Value, isDevelopment, sp.GetServices<ILogEventSink>()));
        services.AddSingleton(sp => new DiagnosticContext(sp.GetRequiredService<Serilog.ILogger>()));
        services.AddSingleton<IDiagnosticContext>(sp => sp.GetRequiredService<DiagnosticContext>());
        services.AddSingleton<ILoggerProvider>(sp => new SerilogLoggerProvider(sp.GetRequiredService<Serilog.ILogger>(), dispose: false));
        return services;
    }

    /// <param name="extraSinks">Additional sinks registered in the container (the tests add an in-memory one).</param>
    public static Serilog.ILogger Create(LoggingOptions options, bool isDevelopment, IEnumerable<ILogEventSink>? extraSinks = null)
    {
        var folder = string.IsNullOrWhiteSpace(options.Folder) ? Path.Combine(AppContext.BaseDirectory, "logs") : options.Folder;

        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning) // the request log below replaces these
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .Enrich.WithProperty("Application", "ged_banque")
            .WriteTo.File(new CompactJsonFormatter(), Path.Combine(folder, "ged_banque-.json"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: null,                                   // never the default of 31 files
                retainedFileTimeLimit: TimeSpan.FromDays(options.RetentionDays),
                fileSizeLimitBytes: options.MaxFileSizeMegabytes * 1024L * 1024,
                rollOnFileSizeLimit: true,
                shared: true);                                                  // the emergency command writes there too

        if (isDevelopment) configuration.WriteTo.Console();

        // The source is created by the installation script (New-EventLog), never by the program.
        if (OperatingSystem.IsWindows() && options.EventLog)
            configuration.WriteTo.EventLog(AdminHost.EventLogSource, manageEventSource: false, restrictedToMinimumLevel: LogEventLevel.Error);

        foreach (var sink in extraSinks ?? [])
            configuration.WriteTo.Sink(sink);

        return configuration.CreateLogger();
    }
}

/// <summary>Masks personal data before it reaches a log line.</summary>
public static class LogMasking
{
    /// <summary><c>jean.dupont@banque.com</c> becomes <c>j***@banque.com</c>: enough to recognise a mailbox, not to harvest it.</summary>
    public static string Email(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return "(vide)";

        var at = address.IndexOf('@');
        return at <= 0 ? "***" : address[0] + "***" + address[at..];
    }
}
