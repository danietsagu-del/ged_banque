using System.IO.Compression;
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

/// <summary>Plan item 2.1: which ZIP may be used, hashes verified before anything is handed over, and the fallbacks when the ZIP or the space is wrong.</summary>
[Collection(GedCollection.Name)]
public sealed class ArchiveRetrievalIntegrityTests(GedFixture fixture) : IAsyncLifetime
{
    private static readonly byte[] Content = "%PDF-1.4 the real content"u8.ToArray();
    private static readonly DateTime ArchivedAt = new(2026, 6, 1, 10, 0, 0);

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private string Physical(string logical) => Path.Combine(Root, logical.Replace('/', Path.DirectorySeparatorChar));

    private sealed record Scene(Guid DocumentId, Guid RequestId, string ArchivePath, Guid ZipId);

    /// <summary>An archived document D1 whose active version v1 sits in archive/, a ZIP holding it, and an accepted request.</summary>
    private async Task<Scene> BuildAsync(DateTime zipDate, int zipEntryVersion = 1, byte[]? zipEntryContent = null,
        bool corruptZip = false, string? hash = null, bool fileInNeighbourSpace = false)
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var email = $"req-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.AgentBancaire, "AUD");

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var documentId = data.Documents["D1"];
        var document = await db.Documents.Include(d => d.Versions).SingleAsync(d => d.Id == documentId);
        var version = document.Versions.Single();

        var archivePath = $"archive/{documentId}/f.pdf";
        var recorded = fileInNeighbourSpace ? archivePath : archivePath;
        var physicalArchive = Physical(fileInNeighbourSpace ? $"document/{documentId}/f.pdf" : archivePath);
        Directory.CreateDirectory(Path.GetDirectoryName(physicalArchive)!);
        File.Move(Physical(version.CheminFichier), physicalArchive, overwrite: true);
        await File.WriteAllBytesAsync(physicalArchive, Content);

        version.CheminFichier = recorded;
        version.Sha256 = hash ?? ContentHashOf(Content);
        document.Statut = StatutDocument.Archive;
        document.DateArchivage = ArchivedAt;

        var zipLogical = $"archive/ARCHIVE_TEST_2026_{Guid.NewGuid():N}.zip";
        var zipPhysical = Physical(zipLogical);
        Directory.CreateDirectory(Path.GetDirectoryName(zipPhysical)!);
        if (corruptZip)
        {
            await File.WriteAllBytesAsync(zipPhysical, "this is not a zip file at all"u8.ToArray());
        }
        else
        {
            await using var stream = File.Create(zipPhysical);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            await using var entry = zip.CreateEntry("D1.pdf").Open();
            await entry.WriteAsync(zipEntryContent ?? Content);
        }

        var archive = new ArchiveZip { NomFichier = Path.GetFileName(zipLogical), CheminFichier = zipLogical, Annee = 2026, Numero = Random.Shared.Next(1000, 9000), SegmentType = "TEST", DateArchivage = zipDate };
        db.ArchivesZip.Add(archive);
        db.EntreesArchiveZip.Add(new EntreeArchiveZip { ArchiveZipId = archive.Id, DocumentId = documentId, VersionDocumentId = version.Id, NomFichierDansZip = "D1.pdf", ReferenceDocument = document.Reference, NumeroVersion = zipEntryVersion });

        var requester = await db.Employes.SingleAsync(e => e.Utilisateur.Email == email);
        var request = new DemandeAccesDocument { DocumentId = documentId, DemandeurId = requester.Id, DateDemande = DateTime.Now, Motif = "test", Statut = StatutDemandeAcces.Acceptee, Numero = Random.Shared.Next(1000, 90000) };
        db.DemandesAcces.Add(request);
        await db.SaveChangesAsync();
        return new Scene(documentId, request.Id, archivePath, archive.Id);
    }

    private static string ContentHashOf(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    private async Task<(DemandeAccesDocument Request, string Path)> ExtractAsync(Scene scene)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = await db.DemandesAcces.Include(d => d.Document).SingleAsync(d => d.Id == scene.RequestId);
        var path = await scope.ServiceProvider.GetRequiredService<IRecuperationArchiveService>().ExtrairePourDemandeAsync(request);
        return (request, path);
    }

    private async Task<int> OpenAnomaliesAsync(Guid documentId)
    {
        using var scope = fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AnomaliesLog
            .CountAsync(a => a.DocumentId == documentId && a.TypeAnomalie == TypeAnomalie.IncoherenceStockage && !a.EstResolue);
    }

    [Fact]
    public async Task A_ZIP_made_after_the_archiving_and_holding_the_active_version_is_used()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddMinutes(5));

        var (request, path) = await ExtractAsync(scene);

        Assert.Equal(scene.ZipId, request.ArchiveZipId);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Physical(path)));
        Assert.Equal(0, await OpenAnomaliesAsync(scene.DocumentId));
    }

    [Fact]
    public async Task A_ZIP_older_than_the_current_archiving_is_ignored_and_archive_is_used()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddDays(-30)); // trace of a previous archiving

        var (request, path) = await ExtractAsync(scene);

        Assert.Null(request.ArchiveZipId);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Physical(path)));
    }

    [Fact]
    public async Task A_ZIP_holding_another_version_than_the_active_one_is_ignored()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddMinutes(5), zipEntryVersion: 7);

        var (request, _) = await ExtractAsync(scene);

        Assert.Null(request.ArchiveZipId);
    }

    [Fact]
    public async Task A_corrupted_ZIP_falls_back_to_the_archive_space_and_is_reported()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddMinutes(5), corruptZip: true);

        var (request, path) = await ExtractAsync(scene);

        Assert.Null(request.ArchiveZipId);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Physical(path)));
        Assert.Equal(1, await OpenAnomaliesAsync(scene.DocumentId));
    }

    [Fact]
    public async Task A_ZIP_entry_whose_hash_differs_is_never_handed_over_the_archive_copy_is_used_instead()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddMinutes(5), zipEntryContent: "%PDF-1.4 TAMPERED content"u8.ToArray());

        var (request, path) = await ExtractAsync(scene);

        Assert.Null(request.ArchiveZipId);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Physical(path)));
        Assert.Equal(1, await OpenAnomaliesAsync(scene.DocumentId));
    }

    [Fact]
    public async Task When_nothing_matches_the_recorded_hash_the_request_fails_and_no_copy_is_left()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddMinutes(5), hash: new string('0', 64));

        await Assert.ThrowsAsync<ContentHashMismatchException>(() => ExtractAsync(scene));

        using var scope = fixture.Services.CreateScope();
        var request = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == scene.RequestId);
        Assert.Null(request.CheminFichierTemporaire);
        var folder = Physical($"temporaire/Demande_{request.Numero}");
        Assert.False(Directory.Exists(folder) && Directory.GetFiles(folder).Length > 0, "a copy that failed the hash check must be deleted");
    }

    [Fact]
    public async Task A_file_found_only_in_the_neighbouring_space_is_served_and_reported()
    {
        var scene = await BuildAsync(zipDate: ArchivedAt.AddDays(-30), fileInNeighbourSpace: true);

        var (_, path) = await ExtractAsync(scene);

        Assert.Equal(Content, await File.ReadAllBytesAsync(Physical(path)));
        Assert.Equal(1, await OpenAnomaliesAsync(scene.DocumentId));
    }
}
