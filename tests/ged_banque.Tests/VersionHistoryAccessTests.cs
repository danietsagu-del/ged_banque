using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>A new version never hides the previous ones: everybody who may see the document previews its history; an agent never downloads.</summary>
[Collection(GedCollection.Name)]
public sealed class VersionHistoryAccessTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly (string Name, string Role, string Direction)[] Profiles =
    [
        ("admin", RoleNames.AdministrateurIT, "AUD"),
        ("editorAUD", RoleNames.Editeur, "AUD"),
        ("editorJUR", RoleNames.Editeur, "JUR"),
        ("agentAUD", RoleNames.AgentBancaire, "AUD"),
        ("agentJUR", RoleNames.AgentBancaire, "JUR")
    ];

    private async Task<Dictionary<string, (HttpClient Client, AccessSubject Subject)>> SignInAllAsync()
    {
        var result = new Dictionary<string, (HttpClient, AccessSubject)>();
        foreach (var (name, role, direction) in Profiles)
        {
            var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
            var userId = await fixture.CreateUserAsync(email, role, direction);
            var client = fixture.Factory.CreateAppClient();
            Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

            using var scope = fixture.Services.CreateScope();
            var subject = (await scope.ServiceProvider.GetRequiredService<IAccessSubjectLoader>().LoadAsync(userId))!;
            result[name] = (client, subject);
        }

        return result;
    }

    private async Task<Guid> AddSupersededVersionAsync(Guid documentId, string existingLogicalPath)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var version = new VersionDocument
        {
            DocumentId = documentId, NumeroVersion = 2, DateDebutValidite = DateTime.Now.AddDays(-10),
            DateFinValidite = DateTime.Now.AddDays(-5), EstActive = false, CheminFichier = existingLogicalPath
        };
        db.Versions.Add(version);
        await db.SaveChangesAsync();
        return version.Id;
    }

    [Fact]
    public async Task A_superseded_version_stays_previewable_by_everybody_who_may_see_the_document_but_only_non_agents_download_it()
    {
        var people = await SignInAllAsync();
        var data = await AccessDataset.CreateAsync(fixture);
        var oldD1 = await AddSupersededVersionAsync(data.Documents["D1"], $"document/{data.Prefix}D1/f.pdf");
        var oldD7 = await AddSupersededVersionAsync(data.Documents["D7"], $"document/{data.Prefix}D7/f.pdf");
        var failures = new List<string>();

        foreach (var (name, (client, _)) in people)
        {
            // D1 is public: every profile previews the old version (the history is never hidden); an agent never downloads.
            foreach (var action in new[] { "Previsualiser", "PrevisualiserFlux" })
            {
                var preview = await client.GetAsync($"/Documents/{action}?versionId={oldD1}");
                if (preview.StatusCode != HttpStatusCode.OK) failures.Add($"{name}/D1/{action}: expected 200, got {(int)preview.StatusCode}");
            }

            var download = await client.GetAsync($"/Documents/Telecharger?versionId={oldD1}");
            var expected = name.StartsWith("agent") ? HttpStatusCode.Redirect : HttpStatusCode.OK;
            if (download.StatusCode != expected) failures.Add($"{name}/D1/Telecharger: expected {(int)expected}, got {(int)download.StatusCode}");
        }

        // The archive gate still applies to the versions of an archived document: an agent gets nothing, the editor of its direction sees it.
        foreach (var action in new[] { "Previsualiser", "PrevisualiserFlux", "Telecharger" })
        {
            var archived = await people["agentAUD"].Client.GetAsync($"/Documents/{action}?versionId={oldD7}");
            Assert.Equal("text/html", archived.Content.Headers.ContentType?.MediaType); // the request page, never the file
            Assert.Contains("modalAccesArchive", await archived.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.OK, (await people["admin"].Client.GetAsync($"/Documents/Previsualiser?versionId={oldD7}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await people["editorAUD"].Client.GetAsync($"/Documents/Previsualiser?versionId={oldD7}")).StatusCode);

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task The_document_page_lists_every_version_to_everybody_and_offers_the_download_only_to_non_agents()
    {
        var people = await SignInAllAsync();
        var data = await AccessDataset.CreateAsync(fixture);
        var oldVersion = await AddSupersededVersionAsync(data.Documents["D1"], $"document/{data.Prefix}D1/f.pdf");
        var failures = new List<string>();

        foreach (var (name, (client, _)) in people)
        {
            var html = WebUtility.HtmlDecode(await (await client.GetAsync($"/Documents/Details/{data.Documents["D1"]}")).Content.ReadAsStringAsync());
            var canDownload = !name.StartsWith("agent");
            foreach (var version in new[] { oldVersion, data.Versions["D1"] })
            {
                if (!html.Contains($"Previsualiser?versionId={version}")) failures.Add($"{name}: version {version} has no preview link");
                if (html.Contains($"Telecharger?versionId={version}") != canDownload) failures.Add($"{name}: download link of {version} should be {(canDownload ? "present" : "absent")}");
            }

            if (!html.Contains("Archivée") || !html.Contains("Active")) failures.Add($"{name}: both statuses (Active, Archivée) must be shown");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task CanViewVersionAsync_combines_the_document_rules_with_the_history_rule()
    {
        var people = await SignInAllAsync();
        var data = await AccessDataset.CreateAsync(fixture);
        var oldD1 = await AddSupersededVersionAsync(data.Documents["D1"], $"document/{data.Prefix}D1/f.pdf");
        using var scope = fixture.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<IDocumentAccessPolicy>();

        foreach (var (name, (_, subject)) in people)
        {
            Assert.True(await policy.CanViewVersionAsync(subject, data.Versions["D1"]), $"{name}: active version of a public document");
            Assert.True(await policy.CanViewVersionAsync(subject, oldD1), $"{name}: superseded version of a public document");
            // A hidden document hides all its versions, whatever the role.
            Assert.False(await policy.CanViewVersionAsync(subject, data.Versions["D6"]), $"{name}: inactive document");
            Assert.False(await policy.CanViewVersionAsync(subject, Guid.NewGuid()));
            Assert.Equal(!name.StartsWith("agent"), policy.MayDownload(subject));
        }

        // The archive gate still applies to the active version of an archived document.
        Assert.False(await policy.CanViewVersionAsync(people["agentAUD"].Subject, data.Versions["D7"]));
        Assert.True(await policy.CanViewVersionAsync(people["editorAUD"].Subject, data.Versions["D7"]));
    }
}
