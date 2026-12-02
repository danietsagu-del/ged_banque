using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 1.1 (PR 2): every read action answers according to the access rules table, through real HTTP:
/// 404 when the document is not visible, the archive page when it is visible but archived, the content otherwise.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class ReadAccessHttpTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly (string Name, string Role, string Direction)[] Profiles =
    [
        ("admin", RoleNames.AdministrateurIT, "AUD"),
        ("editorAUD", RoleNames.Editeur, "AUD"),
        ("editorJUR", RoleNames.Editeur, "JUR"),
        ("agentAUD", RoleNames.AgentBancaire, "AUD"),
        ("agentJUR", RoleNames.AgentBancaire, "JUR"),
        ("hrDCH", RoleNames.HumanResources, "DCH"),
        ("agentWithoutEmploye", RoleNames.AgentBancaire, "AUD")
    ];

    private async Task<Dictionary<string, HttpClient>> SignInAllAsync()
    {
        var clients = new Dictionary<string, HttpClient>();
        foreach (var (name, role, direction) in Profiles)
        {
            var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
            var userId = await fixture.CreateUserAsync(email, role, direction);
            if (name == "agentWithoutEmploye")
            {
                using var scope = fixture.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.Employes.RemoveRange(db.Employes.Where(e => e.UtilisateurId == userId));
                await db.SaveChangesAsync();
            }

            var client = fixture.Factory.CreateAppClient();
            var login = await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
            Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
            clients[name] = client;
        }

        return clients;
    }

    private async Task<(string Prefix, Dictionary<string, Guid> Documents, Dictionary<string, Guid> Versions)> DatasetAsync()
    {
        var dataset = await AccessDataset.CreateAsync(fixture);
        return (dataset.Prefix, dataset.Documents, dataset.Versions);
    }

    private static bool IsArchivePage(string html) => html.Contains("modalAccesArchive");

    [Fact]
    public async Task Details_follows_the_rules_table_for_every_profile_and_document()
    {
        var clients = await SignInAllAsync();
        var (_, documents, _) = await DatasetAsync();
        var failures = new List<string>();

        foreach (var (name, expected) in AccessPolicyMatrixTests.Expected.Where(e => clients.ContainsKey(e.Key)))
        foreach (var key in AccessPolicyMatrixTests.AllDocuments)
        {
            var response = await clients[name].GetAsync($"/Documents/Details/{documents[key]}");
            var html = response.StatusCode == HttpStatusCode.OK ? await response.Content.ReadAsStringAsync() : "";

            var actual = response.StatusCode == HttpStatusCode.NotFound ? "404"
                : response.StatusCode != HttpStatusCode.OK ? response.StatusCode.ToString()
                : IsArchivePage(html) ? "archive-page" : "document";
            var wanted = expected.Granted.Contains(key) ? "document"
                : expected.ArchiveRequired.Contains(key) ? "archive-page" : "404";

            if (actual != wanted) failures.Add($"{name}/{key}: expected {wanted}, got {actual}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Download_and_preview_follow_the_rules_table_for_every_profile_and_document()
    {
        var clients = await SignInAllAsync();
        var (_, _, versions) = await DatasetAsync();
        var failures = new List<string>();

        foreach (var (name, expected) in AccessPolicyMatrixTests.Expected.Where(e => clients.ContainsKey(e.Key)))
        foreach (var key in AccessPolicyMatrixTests.AllDocuments)
        foreach (var action in new[] { "Telecharger", "Previsualiser", "PrevisualiserFlux" })
        {
            var response = await clients[name].GetAsync($"/Documents/{action}?versionId={versions[key]}");
            var contentType = response.Content.Headers.ContentType?.MediaType;
            var html = contentType == "text/html" ? await response.Content.ReadAsStringAsync() : "";

            var actual = response.StatusCode == HttpStatusCode.NotFound ? "404"
                : response.StatusCode != HttpStatusCode.OK ? response.StatusCode.ToString()
                : IsArchivePage(html) ? "archive-page" : "content";
            var wanted = expected.Granted.Contains(key) ? "content"
                : expected.ArchiveRequired.Contains(key) ? "archive-page" : "404";

            // A bank agent only previews: asking for the download sends them back to the fiche, never the file.
            if (action == "Telecharger" && name.StartsWith("agent") && wanted == "content") wanted = "Found";

            // The preview page of a displayable file is an HTML page, not the file: it still counts as content.
            if (action == "Previsualiser" && wanted == "content" && actual == "archive-page") actual = "wrongly-archive-page";
            if (actual != wanted) failures.Add($"{name}/{key}/{action}: expected {wanted}, got {actual}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task The_list_and_the_export_contain_exactly_the_visible_documents()
    {
        var clients = await SignInAllAsync();
        var (prefix, _, _) = await DatasetAsync();
        var failures = new List<string>();
        // D7 and D8 are archived: the list shows what is online, the Archives page what is archived; together, what the person may see.
        string[] archivedKeys = ["D7", "D8"];

        foreach (var (name, expected) in AccessPolicyMatrixTests.Expected.Where(e => clients.ContainsKey(e.Key)))
        {
            var online = expected.Visible.Except(archivedKeys).Order().ToArray();
            var archived = expected.Visible.Intersect(archivedKeys).Order().ToArray();

            var list = await (await clients[name].GetAsync("/Documents")).Content.ReadAsStringAsync();
            var inList = AccessPolicyMatrixTests.AllDocuments.Where(k => list.Contains(prefix + k)).Order().ToArray();
            if (!online.SequenceEqual(inList))
                failures.Add($"{name}: list [{string.Join(",", inList)}], expected [{string.Join(",", online)}]");

            var archivesPage = await (await clients[name].GetAsync("/Documents/Archives")).Content.ReadAsStringAsync();
            var inArchives = AccessPolicyMatrixTests.AllDocuments.Where(k => archivesPage.Contains(prefix + k)).Order().ToArray();
            if (!archived.SequenceEqual(inArchives))
                failures.Add($"{name}: archives [{string.Join(",", inArchives)}], expected [{string.Join(",", archived)}]");

            var export = await clients[name].GetAsync("/Documents/ExporterExcel");
            if (name.StartsWith("agent") || name.StartsWith("hr"))
            {
                // Agents and human resources fail the role filter: neither a file nor a list leaks.
                if (export.StatusCode == HttpStatusCode.OK) failures.Add($"{name}: the export must be refused");
                continue;
            }

            var csv = await export.Content.ReadAsStringAsync();
            var inExport = AccessPolicyMatrixTests.AllDocuments.Where(k => csv.Contains(prefix + k)).Order().ToArray();
            if (!online.SequenceEqual(inExport))
                failures.Add($"{name}: export [{string.Join(",", inExport)}], expected [{string.Join(",", online)}]");

            var archivedCsv = await (await clients[name].GetAsync("/Documents/ExporterExcel?Archives=true")).Content.ReadAsStringAsync();
            var inArchivedExport = AccessPolicyMatrixTests.AllDocuments.Where(k => archivedCsv.Contains(prefix + k)).Order().ToArray();
            if (!archived.SequenceEqual(inArchivedExport))
                failures.Add($"{name}: archived export [{string.Join(",", inArchivedExport)}], expected [{string.Join(",", archived)}]");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task A_hidden_document_is_recorded_once_per_user_document_and_hour_with_its_origin()
    {
        var clients = await SignInAllAsync();
        var (_, documents, _) = await DatasetAsync();
        var client = clients["agentAUD"];
        client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");

        for (var attempt = 0; attempt < 3; attempt++)
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Documents/Details/{documents["D2"]}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Documents/Details/{documents["D4"]}")).StatusCode);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var anomalies = await db.AnomaliesLog
            .Where(a => a.TypeAnomalie == TypeAnomalie.AccesNonAutorise && (a.DocumentId == documents["D2"] || a.DocumentId == documents["D4"]))
            .ToListAsync();

        Assert.Equal(2, anomalies.Count); // D2 once (not three times), D4 once
        Assert.All(anomalies, a => Assert.Contains("[origine : cross-site]", a.Description));
    }
}
