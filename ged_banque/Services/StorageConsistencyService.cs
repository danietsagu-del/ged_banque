using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

public enum VersionIssueKind
{
    /// <summary>The file is in neither space nor in the folder of its document.</summary>
    Missing,

    /// <summary>The file exists, but not where the row says (neighbouring space or same document folder): the recorded path is stale.</summary>
    StalePath,

    /// <summary>The file is empty.</summary>
    Empty,

    /// <summary>The size differs from the one recorded when the file was written (truncated or replaced).</summary>
    SizeDiffers,

    /// <summary>The content hash differs from the one recorded when the file was written.</summary>
    HashDiffers
}

public sealed record VersionIssue(
    Guid VersionId, Guid DocumentId, string Reference, string Title, int Number, bool IsActive, StatutDocument Status,
    string RecordedPath, VersionIssueKind Kind, string? FoundAt, string? Detail);

/// <summary>A file under document/{id}/ or archive/{id}/ of an EXISTING document that no version points to (database restored older than the share).</summary>
public sealed record LostVersion(Guid DocumentId, string Reference, string LogicalPath, long Length, DateTime LastWriteUtc);

/// <summary>A file under document/{guid}/ whose guid is no document, old enough and referenced by nothing: may be put in quarantine.</summary>
public sealed record OrphanCandidate(string LogicalPath, long Length, DateTime LastWriteUtc);

public sealed record ConsistencyReport(
    int VersionCount, int FileCount, IReadOnlyList<VersionIssue> VersionIssues, IReadOnlyList<LostVersion> LostVersions,
    IReadOnlyList<OrphanCandidate> Orphans, IReadOnlyList<string> OtherUnreferenced)
{
    public bool IsClean => VersionIssues.Count == 0 && LostVersions.Count == 0 && Orphans.Count == 0 && OtherUnreferenced.Count == 0;
}

public interface IStorageConsistencyService
{
    /// <summary>The whole inventory (no limit). Read-only: it never writes to the database or the share.</summary>
    Task<ConsistencyReport> AnalyzeAsync(CancellationToken cancellationToken = default);

    /// <summary>Points a version back to the file that exists (neighbouring space or document folder). Never deletes or moves a file.</summary>
    Task<bool> RepairAsync(Guid versionId, Employe? actor, CancellationToken cancellationToken = default);

    /// <summary>Attaches a lost file as a NON-active historical version, under a version number typed by the administrator.</summary>
    Task<(bool Ok, string Message)> AttachAsync(Guid documentId, string logicalPath, int versionNumber, Employe? actor, CancellationToken cancellationToken = default);

    /// <summary>Moves an orphan candidate to quarantine/ (never deletes it).</summary>
    Task<(bool Ok, string Message)> QuarantineAsync(string logicalPath, Employe? actor, CancellationToken cancellationToken = default);

    /// <summary>Compares recorded hashes with the files. <paramref name="bucket"/> selects 1/30 of the stock (the whole stock is seen in 30 days); null = everything.</summary>
    Task<int> VerifyHashesAsync(int? bucket, CancellationToken cancellationToken = default);

    /// <summary>Records every finding of a report as an open anomaly (once per finding).</summary>
    Task<int> RecordAnomaliesAsync(ConsistencyReport report, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes leftovers of temporary/ (and temporary/import/) older than 24 h, except the copy of an access request that is still
    /// valid (checked in the database at the moment of the deletion). Never touches the space roots or any other space.
    /// </summary>
    Task<int> SweepTemporaryAsync(CancellationToken cancellationToken = default);
}

public sealed partial class StorageConsistencyService(
    ApplicationDbContext db, IStockageFichiers storage, TimeProvider time, IAuditService audit, ILogger<StorageConsistencyService> logger)
    : IStorageConsistencyService
{
    public const int HashBuckets = 30;
    public static readonly TimeSpan OrphanMinimumAge = TimeSpan.FromHours(24);

    [GeneratedRegex(@"^(document|archive)/([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})/([^/]+)$")]
    private static partial Regex DocumentFilePattern();

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    /// <summary>Today's slice of the rotating hash check: 0..29.</summary>
    public static int BucketOf(Guid id) => (int)(BitConverter.ToUInt32(id.ToByteArray(), 0) % HashBuckets);

    public async Task<ConsistencyReport> AnalyzeAsync(CancellationToken cancellationToken = default)
    {
        var versions = await db.Versions.AsNoTracking().Include(v => v.Document).ToListAsync(cancellationToken);
        var documents = await db.Documents.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.Reference, cancellationToken);
        var inventory = storage.ListerFichiers().ToDictionary(f => Normalize(f.LogicalPath), StringComparer.OrdinalIgnoreCase);
        var remaining = new HashSet<string>(inventory.Keys, StringComparer.OrdinalIgnoreCase);

        var issues = new List<VersionIssue>();
        foreach (var version in versions)
        {
            var recorded = Normalize(version.CheminFichier);
            VersionIssue Issue(VersionIssueKind kind, string? foundAt = null, string? detail = null) => new(
                version.Id, version.DocumentId, version.Document.Reference, version.Document.Titre, version.NumeroVersion, version.EstActive,
                version.Document.Statut, version.CheminFichier, kind, foundAt, detail);

            if (Path.IsPathRooted(version.CheminFichier)) // legacy absolute path: outside the inventory, checked directly
            {
                if (!storage.Existe(version.CheminFichier)) { if (version.Document.EstActif) issues.Add(Issue(VersionIssueKind.Missing)); }
                else if (storage.ObtenirTaille(version.CheminFichier) == 0) issues.Add(Issue(VersionIssueKind.Empty));
                continue;
            }

            if (inventory.TryGetValue(recorded, out var file))
            {
                remaining.Remove(recorded);
                if (file.Length == 0) issues.Add(Issue(VersionIssueKind.Empty));
                else if (version.SizeBytes.HasValue && version.SizeBytes.Value != file.Length)
                    issues.Add(Issue(VersionIssueKind.SizeDiffers, detail: $"{file.Length} octets au lieu de {version.SizeBytes}"));
                continue;
            }

            var found = FindElsewhere(version, recorded, inventory);
            if (found is null)
            {
                // A deactivated (soft-deleted) document whose file is gone has nothing left to protect: not an incoherence to repair.
                if (version.Document.EstActif) issues.Add(Issue(VersionIssueKind.Missing));
            }
            else
            {
                remaining.Remove(found);
                issues.Add(Issue(VersionIssueKind.StalePath, found));
            }
        }

        // Files referenced elsewhere than in Versions: the user guide and the ZIP archives.
        foreach (var path in await db.GuidesUtilisation.Select(g => g.CheminFichier).ToListAsync(cancellationToken))
            remaining.Remove(Normalize(path));
        foreach (var path in await db.ArchivesZip.Select(a => a.CheminFichier).ToListAsync(cancellationToken))
            remaining.Remove(Normalize(path));

        var now = time.GetUtcNow().UtcDateTime;
        var lost = new List<LostVersion>();
        var orphans = new List<OrphanCandidate>();
        var others = new List<string>();
        foreach (var path in remaining.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (path.StartsWith(EspaceStockage.Temporaire + "/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(EspaceStockage.Quarantaine + "/", StringComparison.OrdinalIgnoreCase))
                continue; // transient by nature / already set aside

            var match = DocumentFilePattern().Match(path);
            var info = inventory[path];
            if (match.Success && Guid.TryParse(match.Groups[2].Value, out var documentId))
            {
                if (documents.TryGetValue(documentId, out var reference))
                    lost.Add(new LostVersion(documentId, reference, path, info.Length, info.LastWriteUtc));
                else if (match.Groups[1].Value == EspaceStockage.Documents && now - info.LastWriteUtc > OrphanMinimumAge)
                    orphans.Add(new OrphanCandidate(path, info.Length, info.LastWriteUtc));
                else
                    others.Add(path);
            }
            else
            {
                others.Add(path);
            }
        }

        return new ConsistencyReport(versions.Count, inventory.Count, issues, lost, orphans, others);
    }

    // The same file in the neighbouring space, or with the same name in the document's own folder in either space.
    private static string? FindElsewhere(VersionDocument version, string recorded, Dictionary<string, StoredFileInfo> inventory)
    {
        var neighbour = VersionFileResolver.Neighbour(recorded);
        if (neighbour is not null && inventory.ContainsKey(neighbour)) return neighbour;

        var name = Path.GetFileName(recorded);
        foreach (var space in new[] { EspaceStockage.Documents, EspaceStockage.Archives })
        {
            var candidate = $"{space}/{version.DocumentId}/{name}";
            if (inventory.ContainsKey(candidate)) return candidate;
        }

        return null;
    }

    public async Task<bool> RepairAsync(Guid versionId, Employe? actor, CancellationToken cancellationToken = default)
    {
        var version = await db.Versions.Include(v => v.Document).SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken);
        if (version is null || Path.IsPathRooted(version.CheminFichier)) return false;

        var recorded = Normalize(version.CheminFichier);
        if (storage.Existe(recorded)) return false; // nothing to repair

        // Only this document's own folders are searched: the id is a Guid, never a path.
        var inventory = new[] { EspaceStockage.Documents, EspaceStockage.Archives }
            .SelectMany(space => storage.ListerFichiers($"{space}/{version.DocumentId}"))
            .ToDictionary(f => Normalize(f.LogicalPath), StringComparer.OrdinalIgnoreCase);
        var found = FindElsewhere(version, recorded, inventory);
        if (found is null) return false;

        string previous = version.CheminFichier;
        version.CheminFichier = found; // a logical path produced by the inventory itself
        await db.SaveChangesAsync(cancellationToken);
        await audit.JournaliserAsync(actor, TypeActionAudit.StorageRepaired, version.Document.Reference,
            $"Chemin de la version v{version.NumeroVersion} corrigé : « {previous} » -> « {found} ». Aucun fichier déplacé ni supprimé.",
            documentId: version.DocumentId);
        return true;
    }

    public async Task<(bool Ok, string Message)> AttachAsync(
        Guid documentId, string logicalPath, int versionNumber, Employe? actor, CancellationToken cancellationToken = default)
    {
        var path = Normalize(logicalPath ?? string.Empty);
        var match = DocumentFilePattern().Match(path);
        if (!match.Success || !string.Equals(match.Groups[2].Value, documentId.ToString(), StringComparison.OrdinalIgnoreCase))
            return (false, "Ce fichier n'est pas dans le dossier de ce document.");
        if (versionNumber < 1) return (false, "Le numéro de version doit être au moins 1.");
        if (!AllowedFileTypes.IsAllowed(path)) return (false, "Ce type de fichier n'est pas autorisé.");
        if (!storage.Existe(path)) return (false, "Le fichier n'existe plus dans le stockage.");

        var document = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == documentId, cancellationToken);
        if (document is null) return (false, "Document introuvable.");
        if (await db.Versions.AnyAsync(v => v.CheminFichier == path || v.CheminFichier == path.Replace('/', '\\'), cancellationToken))
            return (false, "Ce fichier est déjà référencé par une version.");
        if (await db.Versions.AnyAsync(v => v.DocumentId == documentId && v.NumeroVersion == versionNumber, cancellationToken))
            return (false, $"La version v{versionNumber} existe déjà pour ce document.");

        string hash;
        await using (var stream = storage.OuvrirLecture(path))
            hash = await ContentIntegrity.HashAsync(stream, cancellationToken);
        var written = storage.ListerFichiers($"{match.Groups[1].Value}/{documentId}").First(f => Normalize(f.LogicalPath) == path).LastWriteUtc.ToLocalTime();

        // Never active: the administrator decides what is current by publishing, not by attaching an old file.
        db.Versions.Add(new VersionDocument
        {
            DocumentId = documentId, NumeroVersion = versionNumber, CheminFichier = path, EstActive = false,
            DateDebutValidite = written, DateFinValidite = written, Sha256 = hash, SizeBytes = storage.ObtenirTaille(path)
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return (false, "Le rattachement a été refusé (numéro de version déjà pris ?).");
        }

        await audit.JournaliserAsync(actor, TypeActionAudit.StorageRepaired, document.Reference,
            $"Fichier « {path} » rattaché comme version historique v{versionNumber} (non active).", documentId: documentId);
        return (true, $"Fichier rattaché comme version v{versionNumber} (historique, non active).");
    }

    public async Task<(bool Ok, string Message)> QuarantineAsync(string logicalPath, Employe? actor, CancellationToken cancellationToken = default)
    {
        var path = Normalize(logicalPath ?? string.Empty);

        // The candidate rules are re-checked at the moment of the action: the report on screen may be stale.
        var report = await AnalyzeAsync(cancellationToken);
        var candidate = report.Orphans.FirstOrDefault(o => string.Equals(o.LogicalPath, path, StringComparison.OrdinalIgnoreCase));
        if (candidate is null) return (false, "Ce fichier n'est plus un candidat à la quarantaine.");

        var match = DocumentFilePattern().Match(candidate.LogicalPath);
        await storage.DeplacerAsync(candidate.LogicalPath, EspaceStockage.Quarantaine, match.Groups[2].Value, cancellationToken, match.Groups[3].Value);
        await audit.JournaliserAsync(actor, TypeActionAudit.StorageRepaired, candidate.LogicalPath,
            "Fichier orphelin déplacé en quarantaine (jamais supprimé).");
        return (true, "Fichier déplacé en quarantaine.");
    }

    public async Task<int> VerifyHashesAsync(int? bucket, CancellationToken cancellationToken = default)
    {
        var versions = await db.Versions.AsNoTracking().Include(v => v.Document)
            .Where(v => v.Sha256 != null).ToListAsync(cancellationToken);

        int mismatches = 0;
        foreach (var version in versions.Where(v => bucket is null || BucketOf(v.Id) == bucket))
        {
            var path = Normalize(version.CheminFichier);
            if (!storage.Existe(path)) continue; // reported as missing by the analysis

            string actual;
            try
            {
                await using var stream = storage.OuvrirLecture(path);
                actual = await ContentIntegrity.HashAsync(stream, cancellationToken);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "A file could not be read for the hash check.");
                continue;
            }

            if (ContentIntegrity.Matches(version.Sha256, actual)) continue;
            mismatches++;
            await AddAnomalyAsync($"« {version.Document.Reference} » v{version.NumeroVersion} : l'empreinte du fichier ne correspond pas à celle enregistrée (fichier modifié ou corrompu).",
                version.DocumentId, cancellationToken);
        }

        await db.SaveChangesAsync(cancellationToken);
        return mismatches;
    }

    public async Task<int> RecordAnomaliesAsync(ConsistencyReport report, CancellationToken cancellationToken = default)
    {
        int added = 0;
        foreach (var issue in report.VersionIssues)
        {
            var what = issue.Kind switch
            {
                VersionIssueKind.Missing => "fichier introuvable",
                VersionIssueKind.StalePath => $"chemin périmé, fichier trouvé dans {issue.FoundAt}",
                VersionIssueKind.Empty => "fichier vide",
                VersionIssueKind.SizeDiffers => $"taille anormale ({issue.Detail})",
                _ => "empreinte différente"
            };
            if (await AddAnomalyAsync($"Cohérence : « {issue.Reference} » v{issue.Number} : {what}.", issue.DocumentId, cancellationToken)) added++;
        }

        foreach (var lost in report.LostVersions)
            if (await AddAnomalyAsync($"Cohérence : « {lost.Reference} » : le fichier « {lost.LogicalPath} » n'est rattaché à aucune version (version perdue).", lost.DocumentId, cancellationToken)) added++;

        await db.SaveChangesAsync(cancellationToken);
        return added;
    }

    [GeneratedRegex(@"^temporaire/Demande_(\d+)/[^/]+$")]
    private static partial Regex RequestCopyPattern();

    public async Task<int> SweepTemporaryAsync(CancellationToken cancellationToken = default)
    {
        var limit = time.GetUtcNow().UtcDateTime - OrphanMinimumAge;
        int deleted = 0;

        foreach (var file in storage.ListerFichiers(EspaceStockage.Temporaire).Where(f => f.LastWriteUtc < limit).ToList())
        {
            var path = Normalize(file.LogicalPath);
            if (!storage.AppartientAEspace(path, EspaceStockage.Temporaire)) continue; // never anything else than temporaire/

            var request = RequestCopyPattern().Match(path);
            if (request.Success && int.TryParse(request.Groups[1].Value, out var number))
            {
                // Checked in the database NOW, not when the list was made: a request accepted meanwhile keeps its copy.
                var now = time.GetLocalNow().DateTime;
                bool valid = await db.DemandesAcces.AsNoTracking().AnyAsync(d =>
                    d.Numero == number && d.Statut == StatutDemandeAcces.Acceptee && d.CheminFichierTemporaire == path
                    && (d.DateExpirationAcces == null || d.DateExpirationAcces > now), cancellationToken);
                if (valid) continue;
            }

            try
            {
                if (storage.Supprimer(path))
                {
                    storage.SupprimerDossierParentSiVide(path);
                    deleted++;
                }
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "A temporary leftover could not be deleted; the next pass will retry.");
            }
        }

        if (deleted > 0) logger.LogInformation("{Count} temporary leftover(s) swept.", deleted);
        return deleted;
    }

    // One OPEN anomaly per finding: a nightly scan must not repeat itself.
    private async Task<bool> AddAnomalyAsync(string description, Guid documentId, CancellationToken cancellationToken)
    {
        if (await db.AnomaliesLog.AnyAsync(a => a.Description == description && !a.EstResolue, cancellationToken)
            || db.ChangeTracker.Entries<AnomalieLog>().Any(e => e.Entity.Description == description))
            return false;

        db.AnomaliesLog.Add(new AnomalieLog
        {
            Description = description, DateHeure = time.GetLocalNow().DateTime, TypeAnomalie = TypeAnomalie.IncoherenceStockage,
            DocumentId = documentId, EstResolue = false
        });
        return true;
    }
}
