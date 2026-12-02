using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>
/// Whether the real-time antivirus was last seen working. While it is not, the on-access scanner answers "unavailable", so every
/// upload is refused (a file is never accepted unchecked because the protection was switched off after the start).
/// </summary>
public sealed class AntivirusHealth
{
    private volatile bool _failed;

    public bool IsFailed => _failed;

    /// <summary>True when the state changed (the caller reports a change once, not at every check).</summary>
    internal bool Set(bool failed)
    {
        bool before = _failed;
        _failed = failed;
        return before != failed;
    }
}

/// <summary>The scanner the periodic self-test uses: a fresh on-access scanner that does NOT read <see cref="AntivirusHealth"/> (else it could never recover).</summary>
public class AntivirusSelfTestScanner(ILoggerFactory loggers)
{
    public virtual IAntivirusScanner Create() => new OnAccessAntivirusScanner(loggers.CreateLogger<OnAccessAntivirusScanner>());

    /// <summary>The content written for the test: null = the standard EICAR string (a test supplies a harmless one).</summary>
    public virtual string? TestContent => null;
}

/// <summary>
/// Replays the EICAR self-test of the real-time antivirus every <see cref="AntivirusOptions.SelfTestIntervalMinutes"/> (the start-up
/// test only proves the protection at start), and every <see cref="RetryInterval"/> while it fails, so that uploads come back soon
/// after the antivirus does. A failure turns <see cref="AntivirusHealth"/> to failed (uploads refused, /sante/pret answers
/// "antivirus"), is logged as critical, and is recorded ONCE per outage as an anomaly with an alert e-mail, written together and
/// tried again at each failing run until they are saved; the next success turns it back. Only for the on-access engine: the other
/// engines ask the antivirus at every upload. (The anomaly is not marked resolved on recovery: the audit tables are insert-only.)
/// </summary>
public sealed class AntivirusSelfTestService(
    IOptions<AntivirusOptions> options, AntivirusHealth health, AntivirusSelfTestScanner scanners, IServiceScopeFactory scopes,
    IOptions<SecurityOptions> security, TimeProvider time, ILogger<AntivirusSelfTestService> logger) : BackgroundService
{
    /// <summary>The pause between two tests while the protection is seen off.</summary>
    public static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(2);

    private bool _outageReported;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || settings.Engine != AntivirusEngine.OnAccess) return;

        var interval = TimeSpan.FromMinutes(settings.SelfTestIntervalMinutes);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(health.IsFailed ? RetryInterval : interval, time, stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Application stopping.
        }
    }

    internal async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        bool working;
        try
        {
            await AntivirusSelfTest.RunAsync(scanners.Create(), logger, Path.GetTempPath(), cancellationToken, scanners.TestContent);
            working = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogCritical(ex, "The periodic antivirus self-test failed: uploads are refused until it passes again.");
            working = false;
        }

        bool changed = health.Set(!working);
        if (working)
        {
            if (changed) logger.LogInformation("The periodic antivirus self-test passes again: uploads are accepted again.");
            _outageReported = false;
            return;
        }

        if (!_outageReported) _outageReported = await ReportOutageAsync(cancellationToken);
    }

    // The anomaly and the alert are written in ONE save: a failure leaves neither, and the next failing run tries again.
    private async Task<bool> ReportOutageAsync(CancellationToken cancellationToken)
    {
        const string description = "L'auto-test de la protection antivirus en temps réel a échoué (le fichier de test EICAR n'est plus bloqué, "
                                   + "ou le test n'a pas pu s'exécuter) : les dépôts de fichiers sont refusés jusqu'à son rétablissement.";
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AnomaliesLog.Add(new AnomalieLog
            {
                TypeAnomalie = TypeAnomalie.AntivirusInactif, Description = description, DateHeure = time.GetLocalNow().DateTime, EstResolue = false
            });
            if (!string.IsNullOrWhiteSpace(security.Value.AlertEmail))
                scope.ServiceProvider.GetRequiredService<IFileCourriels>()
                    .Stage([security.Value.AlertEmail], "[GED] ALERTE : antivirus inactif", description);
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The antivirus outage could not be recorded: tried again at the next test.");
            return false;
        }
    }
}

public static class AntivirusSelfTestRegistration
{
    /// <summary>The state, the scanner of the self-test and the periodic service (one line in Program).</summary>
    public static IServiceCollection AddAntivirusSelfTest(this IServiceCollection services)
    {
        services.AddSingleton<AntivirusHealth>();
        services.AddSingleton<AntivirusSelfTestScanner>();
        services.AddSingleton<AntivirusSelfTestService>();
        services.AddHostedService(sp => sp.GetRequiredService<AntivirusSelfTestService>());
        return services;
    }
}
