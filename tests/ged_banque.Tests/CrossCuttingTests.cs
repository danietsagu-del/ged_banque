using System.Globalization;
using ged_banque.Controllers;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan stage 4, "tests unitaires transverses": CSV escaping and injection, import dates and statuses, copy validity at the exact limit, year rollover, generators under parallel calls.</summary>
[Collection(GedCollection.Name)]
public sealed class CrossCuttingTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // ---- CSV export: a title must never become a formula, and the field must stay one field ----

    [Theory]
    [InlineData("=cmd|' /C calc'!A0", "'=cmd|' /C calc'!A0")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1:A9)", "'@SUM(A1:A9)")]
    [InlineData("\t=1+1", "'=1+1")]                    // a leading tab hides a formula from the first-character check
    [InlineData("\r=1+1", "'=1+1")]                    // so does a leading carriage return
    [InlineData("  =1+1", "'=1+1")]
    [InlineData("a;b", "\"a;b\"")]                     // the separator is quoted
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]  // quotes are doubled
    [InlineData("=a;b", "\"'=a;b\"")]                  // injection AND separator
    [InlineData("line 1\r\nline 2", "line 1  line 2")] // a line break never splits the row
    [InlineData("1=1", "1=1")]                         // only a FIRST character is dangerous
    [InlineData(null, "")]
    public void CSV_fields_are_neutralised(string? input, string expected) => Assert.Equal(expected, DocumentsController.ChampCsv(input));

    // ---- Import dates and statuses ----

    [Theory]
    [InlineData("15/03/2020", 2020, 3, 15)]
    [InlineData("3/4/2020", 2020, 4, 3)]       // always day first, never month first
    [InlineData("2020-03-15", 2020, 3, 15)]
    [InlineData("29/02/2024", 2024, 2, 29)]    // a real leap day
    [InlineData("31/12/2026 23:59", 2026, 12, 31)]
    public void Valid_dates_are_read_day_first_whatever_the_machine_culture(string text, int year, int month, int day)
    {
        foreach (var culture in new[] { "fr-FR", "en-US" })
        {
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            try { Assert.Equal(new DateTime(year, month, day), ImportDocumentsService.ParserDate(text)!.Value.Date); }
            finally { CultureInfo.CurrentCulture = previous; }
        }
    }

    [Theory]
    [InlineData("31/02/2020")]
    [InlineData("29/02/2023")]   // not a leap year
    [InlineData("00/01/2020")]
    [InlineData("13/13/2020")]
    [InlineData("2020-13-01")]
    [InlineData("hier")]
    [InlineData("")]
    public void Impossible_or_unreadable_dates_are_refused_not_guessed(string text) => Assert.Null(ImportDocumentsService.ParserDate(text));

    [Theory]
    [InlineData("En ligne", StatutDocument.EnCours)]
    [InlineData("EN COURS", StatutDocument.EnCours)]
    [InlineData("enligne", StatutDocument.EnCours)]
    [InlineData("Actif", StatutDocument.EnCours)]
    [InlineData("Publié", StatutDocument.EnCours)]
    [InlineData("", StatutDocument.EnCours)]
    [InlineData("Archivé", StatutDocument.Archive)]
    [InlineData("archive", StatutDocument.Archive)]
    [InlineData("Archives", StatutDocument.Archive)]
    public void Status_aliases_are_understood(string text, StatutDocument expected) => Assert.Equal(expected, ImportDocumentsService.ParserStatut(text));

    [Theory]
    [InlineData("brouillon")]
    [InlineData("supprimé")]
    public void An_unknown_status_is_refused(string text) => Assert.Null(ImportDocumentsService.ParserStatut(text));

    // ---- A temporary copy is readable only while the request is accepted AND before the exact expiry ----

    [Fact]
    public void A_copy_is_valid_strictly_before_its_expiry_only_for_an_accepted_request()
    {
        var now = new DateTime(2026, 6, 1, 12, 0, 0);
        DemandeAccesDocument Request(StatutDemandeAcces status, DateTime? expiry) => new() { Statut = status, DateExpirationAcces = expiry };

        Assert.True(Request(StatutDemandeAcces.Acceptee, now.AddTicks(1)).AccesTemporaireValide(now));
        Assert.False(Request(StatutDemandeAcces.Acceptee, now).AccesTemporaireValide(now));           // the exact limit is expired
        Assert.False(Request(StatutDemandeAcces.Acceptee, now.AddTicks(-1)).AccesTemporaireValide(now));
        Assert.False(Request(StatutDemandeAcces.Acceptee, null).AccesTemporaireValide(now));          // no dates: never valid
        foreach (var status in new[] { StatutDemandeAcces.EnAttente, StatutDemandeAcces.Refusee, StatutDemandeAcces.Revoquee })
            Assert.False(Request(status, now.AddHours(5)).AccesTemporaireValide(now));
    }

    // ---- Year rollover: ZIP numbering restarts with the year, at the exact local midnight (the bank is on UTC+1) ----

    private async Task<ArchiveZip> BuildZipAsync(Guid documentId)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var documents = await db.Documents.Include(d => d.Versions).Where(d => d.Id == documentId).ToListAsync();
        return (await scope.ServiceProvider.GetRequiredService<IArchiveZipService>().CreerPourArchivageMasseAsync(documents, null, null)).Archive;
    }

    [Fact]
    public async Task ZIP_numbers_restart_at_local_midnight_on_31_December()
    {
        // Its own host and clock: a fake clock only moves forward, and the shared one must stay where the other tests expect it.
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var clock = host.Factory.Clock;

        Guid first, second;
        await using (var db = host.NewContext())
        {
            var userId = await GedFixture.CreateUserAsync(host.Services, $"yr-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
            var author = (await db.Employes.FirstAsync(e => e.UtilisateurId == userId)).Id;
            var documents = new List<Document>();
            foreach (var reference in new[] { "YR-1", "YR-2" })
            {
                var document = new Document
                {
                    Reference = reference, Titre = "t", DirectionId = (await db.Directions.FirstAsync()).Id, CategorieId = (await db.Categories.FirstAsync()).Id,
                    TypeDocumentId = (await db.TypesDocument.FirstAsync()).Id, EmployeId = author, DatePublication = DateTime.Now, EstActif = true
                };
                var logical = $"archive/{document.Id}/f.pdf";
                Directory.CreateDirectory(Path.Combine(host.Root, "archive", document.Id.ToString()));
                await File.WriteAllTextAsync(Path.Combine(host.Root, logical.Replace('/', Path.DirectorySeparatorChar)), "%PDF-1.4 x");
                document.Versions.Add(new VersionDocument { NumeroVersion = 1, CheminFichier = logical, EstActive = true, DateDebutValidite = DateTime.Now });
                db.Documents.Add(document);
                documents.Add(document);
            }

            await db.SaveChangesAsync();
            first = documents[0].Id; second = documents[1].Id;
        }

        async Task<ArchiveZip> Zip(Guid id)
        {
            using var scope = host.Services.CreateScope();
            var documents = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Documents.Include(d => d.Versions).Where(d => d.Id == id).ToListAsync();
            return (await scope.ServiceProvider.GetRequiredService<IArchiveZipService>().CreerPourArchivageMasseAsync(documents, null, null)).Archive;
        }

        clock.SetUtcNow(new DateTimeOffset(2026, 12, 31, 22, 59, 30, TimeSpan.Zero)); // 23:59:30 in Douala (UTC+1)
        var lastOf2026 = await Zip(first);
        clock.SetUtcNow(new DateTimeOffset(2026, 12, 31, 23, 0, 30, TimeSpan.Zero));  // 00:00:30 on 1 January
        var firstOf2027 = await Zip(second);

        Assert.Equal((2026, 1), (lastOf2026.Annee, lastOf2026.Numero));
        Assert.Equal((2027, 1), (firstOf2027.Annee, firstOf2027.Numero));
        Assert.EndsWith("_2026_0001.zip", lastOf2026.NomFichier);
        Assert.EndsWith("_2027_0001.zip", firstOf2027.NomFichier);
    }

    // ---- Generators under parallel calls: distinct and consecutive ----

    [Fact]
    public async Task Eight_parallel_ZIP_numbers_are_distinct_and_consecutive()
    {
        var data = await AccessDataset.CreateAsync(fixture);

        var zips = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => BuildZipAsync(data.Documents[$"D{i + 1}"])));

        var numbers = zips.Select(z => z.Numero).OrderBy(n => n).ToList();
        Assert.Equal(Enumerable.Range(numbers[0], 8), numbers);
    }

    [Fact]
    public async Task Twenty_parallel_access_requests_get_twenty_distinct_consecutive_numbers()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var requesters = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            var userId = await fixture.CreateUserAsync($"req{i}-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AgentBancaire, "AUD");
            using var scope = fixture.Services.CreateScope();
            requesters.Add(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync());
        }

        // 4 requesters x 5 documents: every pair is new, and no per-user ceiling (10 pending) is reached.
        var results = await Task.WhenAll(requesters.SelectMany(r => Enumerable.Range(1, 5).Select(async d =>
        {
            using var scope = fixture.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IRecuperationArchiveService>().CreerDemandeAsync(data.Documents[$"D{d}"], r, "motif");
        })));

        Assert.All(results, r => Assert.Equal(ResultatCreationDemande.Creee, r.Resultat));
        var numbers = results.Select(r => r.Demande!.Numero).OrderBy(n => n).ToList();
        Assert.Equal(Enumerable.Range(numbers[0], 20), numbers);
    }
}
