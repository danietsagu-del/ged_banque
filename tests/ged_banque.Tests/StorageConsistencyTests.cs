using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1, "Cohérence": the inventory finds every kind of discrepancy, and the actions are explicit, narrow and never destructive.</summary>
[Collection(GedCollection.Name)]
public sealed class StorageConsistencyTests(GedFixture fixture) : IAsyncLifetime
{
    private static readonly byte[] Bytes = "%PDF-1.4 content"u8.ToArray();

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync()
    {
        // Leave the share as found: other tests of the collection inventory it.
        foreach (var space in new[] { "document", "archive", "quarantaine", "temporaire" })
            if (Directory.Exists(Physical(space))) Directory.Delete(Physical(space), recursive: true);
        return Task.CompletedTask;
    }

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    // The application's own "now" (the test clock, in the production time zone), never the machine's DateTime.Now.
    private DateTime Now => fixture.Factory.Clock.GetLocalNow().DateTime;

    private string Physical(string logical) => Path.Combine(Root, logical.Replace('/', Path.DirectorySeparatorChar));

    private string Write(string logical, byte[]? content = null, DateTime? lastWriteUtc = null)
    {
        var path = Physical(logical);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? Bytes);
        if (lastWriteUtc is not null) File.SetLastWriteTimeUtc(path, lastWriteUtc.Value);
        return logical;
    }

    private async Task<T> InScopeAsync<T>(Func<ApplicationDbContext, IStorageConsistencyService, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), scope.ServiceProvider.GetRequiredService<IStorageConsistencyService>());
    }

    // Each document of the dataset gets one version whose recorded path we control.
    private async Task SetVersionAsync(Guid versionId, string path, long? size = null, string? hash = null) =>
        await InScopeAsync(async (db, _) =>
        {
            var version = await db.Versions.SingleAsync(v => v.Id == versionId);
            version.CheminFichier = path; version.SizeBytes = size; version.Sha256 = hash;
            await db.SaveChangesAsync();
            return 0;
        });

    [Fact]
    public async Task Every_kind_of_discrepancy_is_reported_and_a_healthy_version_is_not()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        var healthy = Write($"document/{d.Documents["D1"]}/ok.pdf");
        await SetVersionAsync(d.Versions["D1"], healthy, Bytes.Length);
        await SetVersionAsync(d.Versions["D2"], $"document/{d.Documents["D2"]}/gone.pdf");                       // missing
        Write($"archive/{d.Documents["D3"]}/moved.pdf");
        await SetVersionAsync(d.Versions["D3"], $"document/{d.Documents["D3"]}/moved.pdf");                      // stale: neighbouring space
        await SetVersionAsync(d.Versions["D4"], Write($"document/{d.Documents["D4"]}/empty.pdf", []));          // empty
        await SetVersionAsync(d.Versions["D5"], Write($"document/{d.Documents["D5"]}/cut.pdf"), size: 99999);   // truncated

        var report = await InScopeAsync((_, service) => service.AnalyzeAsync());

        VersionIssueKind? KindOf(string key) => report.VersionIssues.FirstOrDefault(i => i.DocumentId == d.Documents[key])?.Kind;
        Assert.Null(KindOf("D1"));
        Assert.Equal(VersionIssueKind.Missing, KindOf("D2"));
        Assert.Equal(VersionIssueKind.StalePath, KindOf("D3"));
        Assert.Equal(VersionIssueKind.Empty, KindOf("D4"));
        Assert.Equal(VersionIssueKind.SizeDiffers, KindOf("D5"));
        Assert.True(report.FileCount >= 5 && report.VersionCount >= 5);
    }

    [Fact]
    public async Task A_missing_file_is_not_reported_for_a_deactivated_document_but_still_is_for_an_active_one()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        await SetVersionAsync(d.Versions["D1"], $"document/{d.Documents["D1"]}/gone.pdf"); // missing, document stays active
        await SetVersionAsync(d.Versions["D2"], $"document/{d.Documents["D2"]}/gone.pdf"); // missing, document deactivated below
        await InScopeAsync(async (db, _) =>
        {
            (await db.Documents.SingleAsync(x => x.Id == d.Documents["D2"])).EstActif = false;
            await db.SaveChangesAsync();
            return 0;
        });

        var report = await InScopeAsync((_, service) => service.AnalyzeAsync());

        Assert.Contains(report.VersionIssues, i => i.DocumentId == d.Documents["D1"] && i.Kind == VersionIssueKind.Missing);
        Assert.DoesNotContain(report.VersionIssues, i => i.DocumentId == d.Documents["D2"]);
    }

    [Fact]
    public async Task A_lost_version_is_attached_only_with_an_explicit_free_number_and_never_as_the_active_one()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        var documentId = d.Documents["D1"];
        var lost = Write($"document/{documentId}/restored-later.pdf");

        var report = await InScopeAsync((_, s) => s.AnalyzeAsync());
        Assert.Contains(report.LostVersions, l => l.LogicalPath == lost && l.DocumentId == documentId);

        Assert.False((await InScopeAsync((_, s) => s.AttachAsync(documentId, lost, 1, null))).Ok);          // v1 exists
        Assert.False((await InScopeAsync((_, s) => s.AttachAsync(d.Documents["D2"], lost, 5, null))).Ok);   // another document's folder
        Assert.False((await InScopeAsync((_, s) => s.AttachAsync(documentId, "document/../x.pdf", 5, null))).Ok);

        Assert.True((await InScopeAsync((_, s) => s.AttachAsync(documentId, lost, 5, null))).Ok);
        var attached = await InScopeAsync((db, _) => db.Versions.AsNoTracking().SingleAsync(v => v.DocumentId == documentId && v.NumeroVersion == 5));
        Assert.False(attached.EstActive);
        Assert.Equal(64, attached.Sha256!.Length);
        Assert.False((await InScopeAsync((_, s) => s.AttachAsync(documentId, lost, 6, null))).Ok); // already referenced now
        Assert.True(File.Exists(Physical(lost)));
    }

    [Fact]
    public async Task Only_an_old_unreferenced_file_of_an_unknown_document_may_go_to_quarantine_and_it_is_moved_not_deleted()
    {
        await AccessDataset.CreateAsync(fixture);
        var unknown = Guid.NewGuid();
        var old = Write($"document/{unknown}/old.pdf", lastWriteUtc: DateTime.UtcNow.AddDays(-3));
        var fresh = Write($"document/{Guid.NewGuid()}/fresh.pdf"); // a creation in progress

        var report = await InScopeAsync((_, s) => s.AnalyzeAsync());
        Assert.Contains(report.Orphans, o => o.LogicalPath == old);
        Assert.DoesNotContain(report.Orphans, o => o.LogicalPath == fresh);

        Assert.False((await InScopeAsync((_, s) => s.QuarantineAsync(fresh, null))).Ok);
        Assert.False((await InScopeAsync((_, s) => s.QuarantineAsync("document/GuideUtilisation/x.pdf", null))).Ok);
        Assert.True((await InScopeAsync((_, s) => s.QuarantineAsync(old, null))).Ok);

        Assert.False(File.Exists(Physical(old)));
        Assert.True(File.Exists(Physical($"quarantaine/{unknown}/old.pdf")));
        Assert.True(File.Exists(Physical(fresh)));
    }

    [Fact]
    public async Task The_user_guide_and_ZIP_files_are_never_candidates()
    {
        await AccessDataset.CreateAsync(fixture);
        var guide = Write("document/GuideUtilisation/guide.pdf", lastWriteUtc: DateTime.UtcNow.AddDays(-9));
        var zip = Write("archive/ARCHIVE_TEST_2026_0001.zip", lastWriteUtc: DateTime.UtcNow.AddDays(-9));
        await InScopeAsync(async (db, _) =>
        {
            var employe = await db.Employes.FirstAsync();
            db.GuidesUtilisation.Add(new GuideUtilisation { Titre = "g", CheminFichier = guide, NomFichierOriginal = "g.pdf", PublieParId = employe.Id });
            db.ArchivesZip.Add(new ArchiveZip { NomFichier = "z.zip", CheminFichier = zip, Annee = 2026, Numero = 1, SegmentType = "T", DateArchivage = Now });
            await db.SaveChangesAsync();
            return 0;
        });

        var report = await InScopeAsync((_, s) => s.AnalyzeAsync());

        Assert.DoesNotContain(report.Orphans, o => o.LogicalPath == guide || o.LogicalPath == zip);
        Assert.DoesNotContain(report.OtherUnreferenced, p => p == guide || p == zip);
    }

    [Fact]
    public async Task Repair_points_the_row_at_the_file_that_exists_and_touches_no_file()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        var moved = Write($"archive/{d.Documents["D1"]}/moved.pdf");
        await SetVersionAsync(d.Versions["D1"], $"document/{d.Documents["D1"]}/moved.pdf");
        await SetVersionAsync(d.Versions["D2"], $"document/{d.Documents["D2"]}/nowhere.pdf");

        Assert.True(await InScopeAsync((_, s) => s.RepairAsync(d.Versions["D1"], null)));
        Assert.False(await InScopeAsync((_, s) => s.RepairAsync(d.Versions["D2"], null))); // nothing to point at
        Assert.False(await InScopeAsync((_, s) => s.RepairAsync(d.Versions["D1"], null))); // already fine

        Assert.Equal(moved, (await InScopeAsync((db, _) => db.Versions.AsNoTracking().SingleAsync(v => v.Id == d.Versions["D1"]))).CheminFichier);
        Assert.True(File.Exists(Physical(moved)));
        Assert.Equal(1, await InScopeAsync((db, _) => db.AuditLogs.CountAsync(a => a.TypeAction == TypeActionAudit.StorageRepaired)));
    }

    [Fact]
    public async Task The_hash_check_finds_a_modified_file_and_the_rotating_sample_covers_the_whole_stock_in_30_days()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        var path = Write($"document/{d.Documents["D1"]}/h.pdf");
        await SetVersionAsync(d.Versions["D1"], path, Bytes.Length, new string('a', 64)); // recorded hash is not the file's
        var bucket = StorageConsistencyService.BucketOf(d.Versions["D1"]);

        Assert.Equal(0, await InScopeAsync((_, s) => s.VerifyHashesAsync((bucket + 1) % 30)));
        Assert.Equal(1, await InScopeAsync((_, s) => s.VerifyHashesAsync(bucket)));
        Assert.Equal(1, await InScopeAsync((_, s) => s.VerifyHashesAsync(null)));
        Assert.Equal(1, await InScopeAsync((db, _) => db.AnomaliesLog.CountAsync(a => a.TypeAnomalie == TypeAnomalie.IncoherenceStockage && a.Description.Contains("empreinte"))));

        var buckets = Enumerable.Range(0, 5000).Select(_ => StorageConsistencyService.BucketOf(Guid.NewGuid())).Distinct().Count();
        Assert.Equal(30, buckets); // every version falls in exactly one of the 30 daily slices
    }

    [Fact]
    public async Task Recording_the_findings_creates_one_open_anomaly_per_finding_and_no_duplicates_on_the_next_scan()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        await SetVersionAsync(d.Versions["D1"], $"document/{d.Documents["D1"]}/gone.pdf");

        var first = await InScopeAsync(async (_, s) => await s.RecordAnomaliesAsync(await s.AnalyzeAsync()));
        var second = await InScopeAsync(async (_, s) => await s.RecordAnomaliesAsync(await s.AnalyzeAsync()));

        Assert.True(first >= 1);
        Assert.Equal(0, second);
    }

    [Fact]
    public async Task The_sweep_removes_old_temporary_leftovers_but_never_a_valid_access_copy_a_young_file_or_another_space()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        var old = DateTime.UtcNow.AddDays(-3);
        var leftover = Write("temporaire/abandoned.tmp", lastWriteUtc: old);
        var importLeftover = Write("temporaire/import/old.csv", lastWriteUtc: old);
        var young = Write("temporaire/young.tmp");
        var archive = Write($"archive/{d.Documents["D1"]}/keep.pdf", lastWriteUtc: old);

        // One request still valid (copy kept), one revoked (copy swept).
        var valid = Write("temporaire/Demande_9001/a.pdf", lastWriteUtc: old);
        var revoked = Write("temporaire/Demande_9002/b.pdf", lastWriteUtc: old);
        await InScopeAsync(async (db, _) =>
        {
            var employe = await db.Employes.FirstAsync();
            db.DemandesAcces.Add(new DemandeAccesDocument { Numero = 9001, DocumentId = d.Documents["D1"], DemandeurId = employe.Id, DateDemande = Now, Motif = "m", Statut = StatutDemandeAcces.Acceptee, CheminFichierTemporaire = valid, DateExpirationAcces = Now.AddHours(5) });
            db.DemandesAcces.Add(new DemandeAccesDocument { Numero = 9002, DocumentId = d.Documents["D2"], DemandeurId = employe.Id, DateDemande = Now, Motif = "m", Statut = StatutDemandeAcces.Revoquee, CheminFichierTemporaire = revoked });
            await db.SaveChangesAsync();
            return 0;
        });

        var swept = await InScopeAsync((_, s) => s.SweepTemporaryAsync());

        Assert.Equal(3, swept);
        Assert.False(File.Exists(Physical(leftover)));
        Assert.False(File.Exists(Physical(importLeftover)));
        Assert.False(File.Exists(Physical(revoked)));
        Assert.True(File.Exists(Physical(valid)));
        Assert.True(File.Exists(Physical(young)));
        Assert.True(File.Exists(Physical(archive)));
        Assert.True(Directory.Exists(Physical("temporaire"))); // the space roots stay
    }

    [Fact]
    public async Task The_nightly_scan_records_findings_checks_a_hash_slice_sweeps_and_changes_nothing_else()
    {
        var d = await AccessDataset.CreateAsync(fixture);
        var path = Write($"document/{d.Documents["D1"]}/h.pdf");
        await SetVersionAsync(d.Versions["D1"], path, Bytes.Length, new string('b', 64));
        var swept = Write("temporaire/old.tmp", lastWriteUtc: DateTime.UtcNow.AddDays(-2));
        var stale = Write($"archive/{d.Documents["D2"]}/moved.pdf");
        await SetVersionAsync(d.Versions["D2"], $"document/{d.Documents["D2"]}/moved.pdf");

        using var scope = fixture.Services.CreateScope();
        var job = ActivatorUtilities.CreateInstance<StorageScanService>(scope.ServiceProvider);
        await job.RunOnceAsync();

        // Read-only on rows and files: the stale path is REPORTED, not repaired; nothing is moved.
        Assert.Equal($"document/{d.Documents["D2"]}/moved.pdf", (await InScopeAsync((db, _) => db.Versions.AsNoTracking().SingleAsync(v => v.Id == d.Versions["D2"]))).CheminFichier);
        Assert.True(File.Exists(Physical(stale)));
        Assert.False(File.Exists(Physical(swept)));
        Assert.True(await InScopeAsync((db, _) => db.AnomaliesLog.AnyAsync(a => a.Description.Contains("chemin périmé") && a.DocumentId == d.Documents["D2"])));
    }
}
