using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1a: file operations that undo themselves, readers that do not block moves, folders created on use.</summary>
public sealed class FileFoundationTests
{
    private static string Physical(IsolatedHost host, string logical) =>
        Path.Combine(host.Root, logical.Replace('/', Path.DirectorySeparatorChar));

    private static void Write(IsolatedHost host, string logical)
    {
        var path = Physical(host, logical);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "contenu");
    }

    [Fact]
    public async Task A_failure_after_a_move_puts_the_file_back_and_a_failing_undo_is_recorded_as_an_anomaly()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        Write(host, "document/d1/a.pdf");
        Write(host, "document/d1/b.pdf");

        using (var scope = host.Services.CreateScope())
        {
            var tx = ActivatorUtilities.CreateInstance<FileTransaction>(scope.ServiceProvider);
            await tx.MoveAsync("document/d1/a.pdf", "archive", "d1");
            await tx.MoveAsync("document/d1/b.pdf", "archive", "d1");
            Assert.True(File.Exists(Physical(host, "archive/d1/b.pdf")));

            await tx.RollbackAsync(); // the operation failed after the moves

            Assert.True(File.Exists(Physical(host, "document/d1/a.pdf")));
            Assert.True(File.Exists(Physical(host, "document/d1/b.pdf")));
            Assert.False(File.Exists(Physical(host, "archive/d1/a.pdf")));
        }

        // An undo that cannot work (the moved file vanished) is not silent.
        using (var scope = host.Services.CreateScope())
        {
            var tx = ActivatorUtilities.CreateInstance<FileTransaction>(scope.ServiceProvider);
            await tx.MoveAsync("document/d1/a.pdf", "archive", "d1");
            File.Delete(Physical(host, "archive/d1/a.pdf"));

            await tx.RollbackAsync();

            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.True(await db.AnomaliesLog.AnyAsync(a => a.TypeAnomalie == TypeAnomalie.IncoherenceStockage));
            Assert.Contains(host.Factory.LogEntries, e => e.Level == LogLevel.Critical && e.Message.Contains("Storage inconsistency"));
        }
    }

    [Fact]
    public async Task Archiving_a_document_whose_second_file_is_missing_leaves_the_first_file_in_place()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"ed-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.Editeur);
        Guid documentId;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            var doc = new Document
            {
                Reference = "FF-1", Titre = "t", DatePublication = DateTime.Now, EmployeId = (await db.Employes.FirstAsync()).Id,
                DirectionId = (await db.Directions.FirstAsync(d => d.Code == "AUD")).Id,
                CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id)).Id, TypeDocumentId = type.Id
            };
            doc.Versions.Add(new VersionDocument { NumeroVersion = 1, DateDebutValidite = DateTime.Now, CheminFichier = "document/x/one.pdf", EstActive = false });
            doc.Versions.Add(new VersionDocument { NumeroVersion = 2, DateDebutValidite = DateTime.Now, CheminFichier = "document/x/two.pdf", EstActive = true });
            db.Documents.Add(doc);
            await db.SaveChangesAsync();
            documentId = doc.Id;
        }
        Write(host, "document/x/one.pdf"); // two.pdf does not exist

        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        await client.PostAsync($"/Documents/Archiver/{documentId}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        // Nothing is archived, and the file that had already moved is back where the database says it is.
        Assert.True(File.Exists(Physical(host, "document/x/one.pdf")));
        using var check = host.Services.CreateScope();
        var after = await check.ServiceProvider.GetRequiredService<ApplicationDbContext>().Documents.AsNoTracking()
            .Include(d => d.Versions).SingleAsync(d => d.Id == documentId);
        Assert.Equal(StatutDocument.EnCours, after.Statut);
        Assert.Contains(after.Versions, v => v.CheminFichier == "document/x/one.pdf");
    }

    [Fact]
    public async Task A_file_being_read_can_be_moved_by_an_archive_and_a_copy_leaves_no_partial_file()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        Write(host, "document/r/a.pdf");
        using var scope = host.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IStockageFichiers>();

        using (var reading = storage.OuvrirLecture("document/r/a.pdf"))
        {
            var moved = await storage.DeplacerAsync("document/r/a.pdf", "archive", "r"); // would throw without FileShare.Delete
            Assert.Equal("archive/r/a.pdf", moved);
            Assert.Equal('c', (char)reading.ReadByte()); // the reader still gets its data
        }

        // A failing copy removes its ".partial" file.
        await Assert.ThrowsAsync<FileNotFoundException>(() => storage.CopierDepuisCheminPhysiqueAsync(Path.Combine(host.Root, "absent.bin"), "document", "c"));
        Assert.Empty(Directory.EnumerateFiles(host.Root, "*.partial", SearchOption.AllDirectories));

        // A move onto an existing file never overwrites it.
        Write(host, "document/r/a.pdf");
        await Assert.ThrowsAsync<IOException>(() => storage.DeplacerAsync("document/r/a.pdf", "archive", "r"));
        Assert.Equal("contenu", await File.ReadAllTextAsync(Physical(host, "archive/r/a.pdf")));
    }

    [Fact]
    public async Task The_site_starts_and_its_lists_work_when_the_share_is_missing()
    {
        var missing = Path.Combine(Path.GetTempPath(), "ged_missing_share_" + Guid.NewGuid().ToString("N"));
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["StockageFichiers:CheminRacine"] = missing });
        _ = host.Factory.Server;

        Assert.False(Directory.Exists(missing)); // not created at startup
        var email = $"ed-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.Editeur);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Documents")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/espace/notes-de-service")).StatusCode);
    }
}
