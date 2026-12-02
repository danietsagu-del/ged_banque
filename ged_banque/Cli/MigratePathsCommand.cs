using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Cli;

/// <summary>
/// <c>--migrate-stored-paths [--dry-run]</c> (plan 1.6, data step): versions and ZIP archives whose recorded path is an absolute
/// path or lies outside document/ and archive/ (rows written by the oldest versions of the application) are COPIED into the
/// proper space, the copy is verified against the source hash, and only then the row is updated. The original file is never
/// deleted or moved: it is left where it was, and listed. Run on the copy of the production database first, then in production,
/// and finish with the coherence page.
/// </summary>
public static class MigratePathsCommand
{
    public const string Name = "--migrate-stored-paths";
    public const string DryRunFlag = "--dry-run";

    private static bool InsideSpaces(string path)
    {
        var normalized = path.Replace('\\', '/');
        return !Path.IsPathRooted(path)
               && (normalized.StartsWith(EspaceStockage.Documents + "/", StringComparison.OrdinalIgnoreCase)
                   || normalized.StartsWith(EspaceStockage.Archives + "/", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        bool dryRun = args.Contains(DryRunFlag, StringComparer.Ordinal);
        var db = services.GetRequiredService<ApplicationDbContext>();
        var storage = services.GetRequiredService<IStockageFichiers>();
        var audit = services.GetRequiredService<IAuditService>();

        int moved = 0, unavailable = 0;
        var lines = new List<string>();

        string? Physical(string recorded) => Path.IsPathRooted(recorded) ? recorded : Path.Combine(storage.CheminRacine, recorded);

        async Task<string?> CopyAsync(string recorded, string space, string? subFolder, string label)
        {
            var source = Physical(recorded);
            if (!File.Exists(source))
            {
                unavailable++;
                lines.Add($"{label} : fichier absent ({recorded})");
                return null;
            }

            string sourceHash;
            await using (var read = File.OpenRead(source)) sourceHash = await ContentIntegrity.HashAsync(read);
            if (dryRun) { moved++; lines.Add($"{label} : serait copié vers {space}/ ({recorded})"); return null; }

            var logical = await storage.CopierDepuisCheminPhysiqueAsync(source, space, subFolder);
            await using (var copy = storage.OuvrirLecture(logical))
            {
                if (!ContentIntegrity.Matches(sourceHash, await ContentIntegrity.HashAsync(copy)))
                {
                    storage.Supprimer(logical); // the copy only: the original is never touched
                    unavailable++;
                    lines.Add($"{label} : la copie différait de la source, abandonnée ({recorded})");
                    return null;
                }
            }

            moved++;
            lines.Add($"{label} : {recorded} -> {logical} (original conservé)");
            return logical;
        }

        foreach (var version in await db.Versions.Include(v => v.Document).ToListAsync())
        {
            if (InsideSpaces(version.CheminFichier)) continue;
            var space = version.Document.Statut == StatutDocument.Archive ? EspaceStockage.Archives : EspaceStockage.Documents;
            var logical = await CopyAsync(version.CheminFichier, space, version.DocumentId.ToString(), $"{version.Document.Reference} v{version.NumeroVersion}");
            if (logical is null) continue;

            version.CheminFichier = logical;
            version.Sha256 ??= await HashLogicalAsync(storage, logical);
            version.SizeBytes ??= storage.ObtenirTaille(logical);
            await db.SaveChangesAsync();
        }

        foreach (var zip in await db.ArchivesZip.ToListAsync())
        {
            if (InsideSpaces(zip.CheminFichier)) continue;
            var logical = await CopyAsync(zip.CheminFichier, EspaceStockage.Archives, null, $"ZIP {zip.NomFichier}");
            if (logical is null) continue;

            zip.CheminFichier = logical;
            zip.Sha256 ??= await HashLogicalAsync(storage, logical);
            await db.SaveChangesAsync();
        }

        if (!dryRun)
            await audit.JournaliserTentativeAsync($"{Environment.UserDomainName}\\{Environment.UserName}", TypeActionAudit.StorageRepaired,
                $"Chemins hors espaces migrés par l'outil : {moved} copié(s), {unavailable} absent(s) ou refusé(s).", ResultatAudit.Succes);

        await output.WriteLineAsync($"{(dryRun ? "[simulation] " : "")}{moved} fichier(s) {(dryRun ? "à copier" : "copié(s)")}, {unavailable} absent(s) ou refusé(s). Les originaux ne sont ni déplacés ni supprimés.");
        foreach (var line in lines) await output.WriteLineAsync("  - " + line);
        return AdminExitCode.Success;
    }

    private static async Task<string> HashLogicalAsync(IStockageFichiers storage, string logical)
    {
        await using var stream = storage.OuvrirLecture(logical);
        return await ContentIntegrity.HashAsync(stream);
    }
}
