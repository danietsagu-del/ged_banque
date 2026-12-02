using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Cli;

/// <summary>
/// <c>--fill-file-hashes [--dry-run]</c> (plan 2.1): records the SHA-256 and the size of the files of the rows written before
/// those columns existed. Meant to run first on the COPY of the production database, then on production. It only READS the
/// files; a missing or unreadable file leaves its row untouched and is listed (the coherence page reports it too).
/// </summary>
public static class FillHashesCommand
{
    public const string Name = "--fill-file-hashes";
    public const string DryRunFlag = "--dry-run";

    private const int SaveEvery = 200;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        bool dryRun = args.Contains(DryRunFlag, StringComparer.Ordinal);
        var db = services.GetRequiredService<ApplicationDbContext>();
        var storage = services.GetRequiredService<IStockageFichiers>();
        var audit = services.GetRequiredService<IAuditService>();

        int filled = 0, unavailable = 0, pending = 0;
        var problems = new List<string>();

        var versions = await db.Versions.Include(v => v.Document).Where(v => v.Sha256 == null || v.SizeBytes == null).ToListAsync();
        foreach (var version in versions)
        {
            var (hash, size, problem) = await ReadAsync(storage, version.CheminFichier);
            if (problem is not null)
            {
                unavailable++;
                problems.Add($"{version.Document.Reference} v{version.NumeroVersion} : {problem} ({version.CheminFichier})");
                continue;
            }

            if (!dryRun) { version.Sha256 ??= hash; version.SizeBytes ??= size; pending++; }
            filled++;
            if (pending >= SaveEvery) { await db.SaveChangesAsync(); pending = 0; }
        }

        foreach (var zip in await db.ArchivesZip.Where(z => z.Sha256 == null).ToListAsync())
        {
            var (hash, _, problem) = await ReadAsync(storage, zip.CheminFichier);
            if (problem is not null)
            {
                unavailable++;
                problems.Add($"ZIP {zip.NomFichier} : {problem} ({zip.CheminFichier})");
                continue;
            }

            if (!dryRun) { zip.Sha256 = hash; pending++; }
            filled++;
        }

        if (!dryRun)
        {
            await db.SaveChangesAsync();
            await audit.JournaliserTentativeAsync($"{Environment.UserDomainName}\\{Environment.UserName}", TypeActionAudit.StorageRepaired,
                $"Empreintes SHA-256 renseignées par l'outil : {filled} ligne(s), {unavailable} fichier(s) absent(s) ou illisible(s).", ResultatAudit.Succes);
        }

        await output.WriteLineAsync($"{(dryRun ? "[simulation] " : "")}{filled} ligne(s) {(dryRun ? "à renseigner" : "renseignée(s)")}, {unavailable} fichier(s) absent(s) ou illisible(s).");
        foreach (var line in problems) await output.WriteLineAsync("  - " + line);
        return AdminExitCode.Success;
    }

    private static async Task<(string? Hash, long Size, string? Problem)> ReadAsync(IStockageFichiers storage, string logicalPath)
    {
        try
        {
            if (!storage.Existe(logicalPath)) return (null, 0, "fichier absent");
            await using var stream = storage.OuvrirLecture(logicalPath);
            return (await ContentIntegrity.HashAsync(stream), storage.ObtenirTaille(logicalPath), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, 0, "fichier illisible");
        }
    }
}
