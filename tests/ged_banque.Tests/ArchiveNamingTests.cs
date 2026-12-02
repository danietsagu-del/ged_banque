using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>What the archive space holds is named after the document ("REF - Title (vN)") and, for a mass archive, after its filter and date.</summary>
public sealed class ArchiveNamingTests
{
    [Fact]
    public void A_document_file_is_named_reference_title_and_version_without_accents_or_unsafe_characters()
    {
        var document = new Document { Reference = "NSE-0007", Titre = "Note d'information : budget 2026 / « révisé »" };
        var version = new VersionDocument { NumeroVersion = 2, CheminFichier = "document/x/f.pdf" };

        Assert.Equal("NSE-0007 - Note d information budget 2026 revise (v2).pdf", ArchiveNaming.DocumentFileName(document, version));

        // A title with nothing usable leaves the reference alone; a very long one is cut.
        Assert.Equal("NSE-0007 (v1).pdf", ArchiveNaming.DocumentFileName(new Document { Reference = "NSE-0007", Titre = "???" }, new VersionDocument { NumeroVersion = 1, CheminFichier = "a.pdf" }));
        var longName = ArchiveNaming.DocumentFileName(new Document { Reference = "NSE-0007", Titre = new string('a', 300) }, version);
        Assert.True(longName.Length < 120, longName);
    }

    [Fact]
    public void The_name_of_a_mass_archive_is_the_space_then_the_filter_then_the_date()
    {
        var date = new DateTime(2026, 11, 15, 10, 30, 0);

        Assert.Equal("Notes de service - Direction Audit - Categorie Circulaires - 2026-11-15",
            ArchiveNaming.MassArchiveBaseName("Notes de service", ["Direction Audit", "Catégorie Circulaires"], date));
        Assert.Equal("Procedures - 2026-11-15", ArchiveNaming.MassArchiveBaseName("Procédures", [], date)); // no criterion: the space and the date

        // A very long filter is shortened, the date is always there.
        var name = ArchiveNaming.MassArchiveBaseName("Notes de service", [new string('x', 500), new string('y', 500)], date);
        Assert.EndsWith(" - 2026-11-15", name);
        Assert.True(name.Length < 140, name);
    }

    private static async Task<(Guid Id, string Reference, string Title)> DocumentWithFileAsync(IsolatedHost host, string title)
    {
        var doc = await PublishedDocuments.CreateAsync(host, title);
        var logical = $"document/{doc.DocumentId}/a.pdf";
        var physical = Path.Combine(host.Root, logical.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        await File.WriteAllBytesAsync(physical, "%PDF-1.4 archive"u8.ToArray());
        await host.ScalarAsync<int>($"UPDATE Versions SET CheminFichier = N'{logical}', SizeBytes = {new FileInfo(physical).Length} WHERE DocumentId = '{doc.DocumentId}'; SELECT 1");
        await using var db = host.NewContext();
        var reference = (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == doc.DocumentId)).Reference;
        return (doc.DocumentId, reference, title);
    }

    private static async Task<(HttpClient Client, string Token)> AdminAsync(IsolatedHost host, string page)
    {
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, ged_banque.Models.Enums.RoleNames.AdministrateurIT, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        var html = await (await client.GetAsync(page)).Content.ReadAsStringAsync();
        return (client, Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    }

    [Fact]
    public async Task Archiving_a_document_stores_its_files_in_the_archive_space_under_reference_and_title()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (id, reference, title) = await DocumentWithFileAsync(host, "Note budget révisé");
        var (admin, token) = await AdminAsync(host, $"/Documents/Details/{id}");

        var response = await admin.PostAsync($"/Documents/Archiver/{id}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        await using var db = host.NewContext();
        var version = await db.Versions.AsNoTracking().SingleAsync(v => v.DocumentId == id);
        Assert.Equal($"archive/{id}/{reference} - Note budget revise (v1).pdf", version.CheminFichier);
        Assert.True(File.Exists(Path.Combine(host.Root, version.CheminFichier.Replace('/', Path.DirectorySeparatorChar))));
        _ = title;
    }

    [Fact]
    public async Task A_mass_archive_names_its_zip_after_the_filter_and_the_date_and_never_overwrites_a_name_already_used()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var first = await DocumentWithFileAsync(host, "Circulaire A");
        var second = await DocumentWithFileAsync(host, "Circulaire B");
        var (admin, token) = await AdminAsync(host, $"/Documents/Details/{first.Id}");
        await using var db = host.NewContext();
        var direction = await db.Directions.AsNoTracking().FirstAsync(d => d.Code == "AUD");

        async Task ArchiveAsync(Guid documentId) => Assert.Equal(HttpStatusCode.Redirect,
            (await admin.PostAsync("/espace/notes-de-service/ExecuterArchivageMasse", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["documentsSelectionnes"] = documentId.ToString(),
                ["MotCle"] = "Circulaire", ["DirectionId"] = direction.Id.ToString()
            }))).StatusCode);

        await ArchiveAsync(first.Id);
        await ArchiveAsync(second.Id); // the same filter, the same day

        var today = host.Factory.Clock.GetLocalNow().DateTime.ToString("yyyy-MM-dd");
        var names = await db.ArchivesZip.AsNoTracking().OrderBy(a => a.Numero).Select(a => a.NomFichier).ToListAsync();
        Assert.Equal(2, names.Count);
        Assert.Matches($"^Notes de service - mot cle Circulaire - Direction .+ - {today}\\.zip$", names[0]);
        Assert.Equal(names[0].Replace(".zip", " (2).zip"), names[1]);
        Assert.All(names, n => Assert.True(File.Exists(Path.Combine(host.Root, "archive", n)), n));
    }
}
