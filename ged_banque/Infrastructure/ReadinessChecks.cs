using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Infrastructure;

/// <summary>
/// The checks behind /sante/pret. Each failure is reduced to a NAME (never a path, a number or an exception text):
/// migrations, base, rcsi, partage, emplacements (an espace redirected by a link), capacite, disque, courriels, audit (the
/// application may rewrite the audit tables, see <see cref="AuditWriteOnlyCheck"/>), antivirus (the periodic self-test failed).
/// </summary>
public sealed class ReadinessChecks(
    SchemaState schema,
    ApplicationDbContext db,
    IStockageFichiers storage,
    DiskSpace disks,
    TimeProvider time,
    IOptions<FileStorageOptions> storageOptions,
    IOptions<EmailOptions> emailOptions,
    IOptions<AppDataProtectionOptions> keyOptions,
    IOptions<AuditOptions> auditOptions,
    AntivirusHealth antivirus,
    ILogger<ReadinessChecks> logger)
{
    /// <summary>A local disk (temporary files, key ring, audit copy) with less free space than this is unhealthy.</summary>
    public const long MinimumLocalFreeBytes = 1L * 1024 * 1024 * 1024;

    /// <summary>An unsent e-mail older than this means the dispatcher is stuck.</summary>
    public static readonly TimeSpan StuckEmailAge = TimeSpan.FromHours(1);

    /// <summary>Permanent e-mail failures in the last 24 hours from which the SMTP relay is considered down.</summary>
    public const int EmailFailureThreshold = 10;

    public async Task<IReadOnlyList<string>> RunAsync(CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        if (!schema.IsReady) failures.Add("migrations");

        bool databaseUp = false;
        try
        {
            databaseUp = await db.Database.CanConnectAsync(cancellationToken);
        }
        catch (Exception)
        {
            // reported below
        }

        if (!databaseUp)
            failures.Add("base");
        else
            await CheckDatabaseAsync(failures, cancellationToken);

        await CheckShareAsync(failures, cancellationToken);
        if (StorageLayoutCheck.Violations(storage.CheminRacine).Count > 0) failures.Add("emplacements");
        CheckLocalDisks(failures);
        if (antivirus.IsFailed) failures.Add("antivirus");
        return failures;
    }

    private async Task CheckDatabaseAsync(List<string> failures, CancellationToken cancellationToken)
    {
        try
        {
            var rcsi = await db.Database
                .SqlQuery<bool>($"SELECT CAST(is_read_committed_snapshot_on AS bit) AS [Value] FROM sys.databases WHERE name = DB_NAME()")
                .SingleAsync(cancellationToken);
            if (!rcsi) failures.Add("rcsi");
            if (auditOptions.Value.RequireWriteOnly && schema.IsReady && await AuditWriteOnlyCheck.CanRewriteAuditAsync(db, cancellationToken))
                failures.Add("audit");

            if (emailOptions.Value.Active && schema.IsReady)
            {
                var now = time.GetLocalNow().DateTime;
                var stuckBefore = now - StuckEmailAge;
                var since = now.AddHours(-24);
                bool stuck = await db.CourrielsSortants.AsNoTracking().AnyAsync(c =>
                    (c.Statut == StatutCourriel.EnAttente || c.Statut == StatutCourriel.EnCours) && c.DateCreation < stuckBefore, cancellationToken);
                int failed = await db.CourrielsSortants.AsNoTracking().CountAsync(c =>
                    c.Statut == StatutCourriel.Echec && c.DateCreation >= since, cancellationToken);
                if (stuck || failed >= EmailFailureThreshold) failures.Add("courriels");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "A readiness check on the database could not run.");
            failures.Add("base");
        }
    }

    private async Task CheckShareAsync(List<string> failures, CancellationToken cancellationToken)
    {
        try
        {
            // Writing and deleting a probe file proves that the share is reachable AND writable.
            var (stream, path) = storage.CreerFichierTemporaire("sante-" + Guid.NewGuid().ToString("N") + ".tmp");
            await using (stream) await stream.WriteAsync(new byte[] { 1 }, cancellationToken);
            storage.Supprimer(path);
        }
        catch (Exception)
        {
            failures.Add("partage");
            return;
        }

        if (disks.Measure(storage.CheminRacine) is { Total: > 0 } volume)
        {
            double used = 100.0 * (volume.Total - volume.Free) / volume.Total;
            if (used >= storageOptions.Value.CriticalThresholdPercent)
                failures.Add("capacite");
            else if (used >= storageOptions.Value.WarningThresholdPercent)
                logger.LogWarning("The file share is {Used:0}% full (warning threshold {Threshold}%).", used, storageOptions.Value.WarningThresholdPercent);
        }
    }

    private void CheckLocalDisks(List<string> failures)
    {
        var folders = new[] { Path.GetTempPath(), keyOptions.Value.KeysPath, auditOptions.Value.MirrorFolder };
        foreach (var folder in folders.Where(f => !string.IsNullOrWhiteSpace(f)))
        {
            if (disks.Measure(folder!) is { } volume && volume.Free < MinimumLocalFreeBytes)
            {
                failures.Add("disque");
                return;
            }
        }
    }
}
