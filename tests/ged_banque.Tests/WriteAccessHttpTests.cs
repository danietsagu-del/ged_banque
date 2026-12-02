using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 1.1 (PR 3): every action that changes a document follows the "editable" column of the rules table
/// (an editor changes the documents of their own direction only, Q1), and creation is forced into the author's
/// direction. Verified on the database state after each call.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class WriteAccessHttpTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly string[] ProfileNames = ["admin", "editorAUD", "editorJUR", "agentAUD", "agentJUR", "hrDCH"];

    private static (string Role, string Direction) Profile(string name) => name switch
    {
        "admin" => (RoleNames.AdministrateurIT, "AUD"),
        "editorAUD" => (RoleNames.Editeur, "AUD"),
        "editorJUR" => (RoleNames.Editeur, "JUR"),
        "agentAUD" => (RoleNames.AgentBancaire, "AUD"),
        "hrDCH" => (RoleNames.HumanResources, "DCH"),
        _ => (RoleNames.AgentBancaire, "JUR")
    };

    private async Task<HttpClient> SignInAsync(string name)
    {
        var (role, direction) = Profile(name);
        var email = $"{name.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role, direction);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    /// <summary>An anti-forgery token usable for the whole session: any page of the app carrying a form.</summary>
    private static async Task<string> TokenAsync(HttpClient client, Guid archivedDocumentId)
    {
        foreach (var url in new[] { $"/Documents/Details/{archivedDocumentId}", "/Documents/Create" })
        {
            var response = await client.GetAsync(url);
            if (response.StatusCode != HttpStatusCode.OK) continue;
            var match = Regex.Match(await response.Content.ReadAsStringAsync(), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
            if (match.Success) return match.Groups[1].Value;
        }

        throw new InvalidOperationException("No anti-forgery token found.");
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string token, params (string Key, string Value)[] fields)
    {
        var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        foreach (var (key, value) in fields) content.Add(new StringContent(value), key);
        return client.PostAsync(url, content);
    }

    private static Task<HttpResponseMessage> PostFileAsync(HttpClient client, string url, string token, params (string Key, string Value)[] fields)
    {
        var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        foreach (var (key, value) in fields) content.Add(new StringContent(value), key);
        var file = new ByteArrayContent("%PDF-1.4 new version"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        content.Add(file, "Fichier", "nouvelle.pdf");
        return client.PostAsync(url, content);
    }

    [Fact]
    public async Task Archive_and_reactivate_change_only_the_documents_the_subject_may_edit()
    {
        var failures = new List<string>();

        foreach (var name in ProfileNames)
        {
            var client = await SignInAsync(name);
            var data = await AccessDataset.CreateAsync(fixture);
            var token = await TokenAsync(client, data.Documents["D7"]);
            var expected = AccessPolicyMatrixTests.Expected[name];

            foreach (var key in AccessPolicyMatrixTests.AllDocuments)
            {
                await PostAsync(client, $"/Documents/Archiver/{data.Documents[key]}", token);
                await PostAsync(client, $"/Documents/Desarchiver/{data.Documents[key]}", token);
            }

            // Archive then reactivate: a document that was EnCours ends EnCours, a document archived at the start
            // ends EnCours too, but ONLY when editable. So the end state tells which actions were accepted.
            var after = await data.LoadAsync(fixture);
            foreach (var key in AccessPolicyMatrixTests.AllDocuments)
            {
                var wasArchived = key is "D7" or "D8";
                var editable = expected.MayArchive.Contains(key);
                var expectArchived = wasArchived && !editable;   // untouched archived document stays archived
                var actual = after[key].Statut == StatutDocument.Archive;
                if (actual != expectArchived) failures.Add($"{name}/{key}: archived={actual}, expected {expectArchived}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Archive_alone_is_refused_to_an_editor_on_another_direction_and_to_agents()
    {
        var failures = new List<string>();

        foreach (var name in ProfileNames)
        {
            var client = await SignInAsync(name);
            var data = await AccessDataset.CreateAsync(fixture);
            var token = await TokenAsync(client, data.Documents["D7"]);

            foreach (var key in new[] { "D1", "D2", "D3", "D4", "D5", "D6", "D9" })
                await PostAsync(client, $"/Documents/Archiver/{data.Documents[key]}", token);

            var after = await data.LoadAsync(fixture);
            foreach (var key in new[] { "D1", "D2", "D3", "D4", "D5", "D6", "D9" })
            {
                var archived = after[key].Statut == StatutDocument.Archive;
                var wanted = AccessPolicyMatrixTests.Expected[name].MayArchive.Contains(key);
                if (archived != wanted) failures.Add($"{name}/{key}: archived={archived}, expected {wanted}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task A_new_version_is_accepted_only_for_documents_the_subject_may_edit()
    {
        var failures = new List<string>();

        foreach (var name in ProfileNames)
        {
            var client = await SignInAsync(name);
            var data = await AccessDataset.CreateAsync(fixture);
            var token = await TokenAsync(client, data.Documents["D7"]);

            foreach (var key in AccessPolicyMatrixTests.AllDocuments)
            {
                await client.GetAsync($"/Documents/PublierNouvelleVersion/{data.Documents[key]}");
                await PostFileAsync(client, "/Documents/PublierNouvelleVersion", token,
                    ("DocumentId", data.Documents[key].ToString()));
            }

            var after = await data.LoadAsync(fixture);
            foreach (var key in AccessPolicyMatrixTests.AllDocuments)
            {
                // Archived documents refuse a new version for everyone (they are reactivated first).
                var wanted = AccessPolicyMatrixTests.Expected[name].Editable.Contains(key) && key is not ("D7" or "D8");
                var gotNewVersion = after[key].Versions.Count == 2;
                if (gotNewVersion != wanted) failures.Add($"{name}/{key}: new version={gotNewVersion}, expected {wanted}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Block_and_unblock_are_for_administrators_only_whatever_the_direction()
    {
        var failures = new List<string>();

        foreach (var name in ProfileNames)
        {
            var client = await SignInAsync(name);
            var data = await AccessDataset.CreateAsync(fixture);
            var token = await TokenAsync(client, data.Documents["D7"]);

            await PostAsync(client, $"/Documents/Bloquer/{data.Documents["D1"]}", token);
            await PostAsync(client, $"/Documents/Debloquer/{data.Documents["D5"]}", token);

            var after = await data.LoadAsync(fixture);
            var isAdmin = name == "admin";
            if (after["D1"].EstBloque != isAdmin) failures.Add($"{name}: D1 blocked={after["D1"].EstBloque}");
            if (after["D5"].EstBloque == isAdmin) failures.Add($"{name}: D5 blocked={after["D5"].EstBloque}");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task Mass_archive_ignores_documents_the_subject_may_not_change()
    {
        var editor = await SignInAsync("editorJUR");
        var data = await AccessDataset.CreateAsync(fixture);
        var token = await TokenAsync(editor, data.Documents["D8"]);
        var all = data.Documents.Select(d => ("documentsSelectionnes", d.Value.ToString())).ToArray();

        // The confirmation page lists only what the editor may archive (D9: JUR, active, in progress).
        var confirm = await PostAsync(editor, "/espace/notes-de-service/ConfirmerArchivageMasse", token, all);
        var html = await confirm.Content.ReadAsStringAsync();
        Assert.Contains(data.Prefix + "D9", html);
        foreach (var other in new[] { "D1", "D2", "D3", "D4", "D5", "D6" })
            Assert.DoesNotContain(data.Prefix + other, html);

        // The execution filters again: a forged selection archives only D9.
        await PostAsync(editor, "/espace/notes-de-service/ExecuterArchivageMasse", token, all);
        var after = await data.LoadAsync(fixture);
        Assert.Equal(StatutDocument.Archive, after["D9"].Statut);
        foreach (var other in new[] { "D1", "D2", "D3", "D4", "D5", "D6" })
            Assert.Equal(StatutDocument.EnCours, after[other].Statut);
    }

    // --- Creation ------------------------------------------------------------------------------

    private async Task<(Guid Type, Guid Category, Guid ForeignCategory, Guid Aud, Guid Jur)> ReferenceDataAsync()
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var nse = await db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE");
        var pro = await db.TypesDocument.SingleAsync(t => t.CodeReference == "PRO");
        return (nse.Id,
            (await db.Categories.FirstAsync(c => c.TypeDocumentId == nse.Id)).Id,
            (await db.Categories.FirstAsync(c => c.TypeDocumentId == pro.Id)).Id,
            (await db.Directions.SingleAsync(d => d.Code == "AUD")).Id,
            (await db.Directions.SingleAsync(d => d.Code == "JUR")).Id);
    }

    private async Task<Document?> CreatedAsync(string title)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Documents.AsNoTracking().Include(d => d.DirectionsAutorisees).SingleOrDefaultAsync(d => d.Titre == title);
    }

    private static Task<HttpResponseMessage> CreateAsync(
        HttpClient client, string token, string title, Guid direction, Guid category, Guid type,
        bool visibleToAll, params Guid[] authorized)
    {
        var fields = new List<(string, string)>
        {
            ("Titre", title), ("DirectionId", direction.ToString()), ("CategorieId", category.ToString()),
            ("TypeDocumentId", type.ToString()), ("VisibleParTous", visibleToAll ? "true" : "false")
        };
        fields.AddRange(authorized.Select(a => ("DirectionsAutoriseesIds", a.ToString())));
        return PostFileAsync(client, "/espace/notes-de-service/Create", token, fields.ToArray());
    }

    [Fact]
    public async Task An_editor_chooses_the_direction_of_the_document_they_publish()
    {
        var (type, category, _, aud, jur) = await ReferenceDataAsync();
        var editor = await SignInAsync("editorJUR");
        var token = await TokenAsync(editor, (await AccessDataset.CreateAsync(fixture)).Documents["D8"]);

        await CreateAsync(editor, token, "chosen-direction", aud, category, type, visibleToAll: true);

        var created = await CreatedAsync("chosen-direction");
        Assert.NotNull(created);
        Assert.Equal(aud, created!.DirectionId); // an editor of JUR publishes for AUD: no limit to their own direction any more
    }

    [Fact]
    public async Task A_restricted_document_created_by_an_editor_always_includes_their_direction()
    {
        var (type, category, _, aud, jur) = await ReferenceDataAsync();
        var editor = await SignInAsync("editorJUR");
        var token = await TokenAsync(editor, (await AccessDataset.CreateAsync(fixture)).Documents["D8"]);

        await CreateAsync(editor, token, "restricted-to-aud", jur, category, type, visibleToAll: false, aud);

        var created = await CreatedAsync("restricted-to-aud");
        Assert.NotNull(created);
        Assert.Equal(new[] { aud, jur }.Order(), created!.DirectionsAutorisees.Select(d => d.Id).Order());
    }

    [Fact]
    public async Task An_administrator_chooses_the_direction_and_the_authorized_list_is_kept_as_is()
    {
        var (type, category, _, aud, jur) = await ReferenceDataAsync();
        var admin = await SignInAsync("admin");
        var token = await TokenAsync(admin, (await AccessDataset.CreateAsync(fixture)).Documents["D8"]);

        await CreateAsync(admin, token, "admin-choice", jur, category, type, visibleToAll: false, aud);

        var created = await CreatedAsync("admin-choice");
        Assert.NotNull(created);
        Assert.Equal(jur, created!.DirectionId);
        Assert.Equal(new[] { aud }, created.DirectionsAutorisees.Select(d => d.Id).ToArray());
    }

    [Fact]
    public async Task Invalid_creations_are_rejected_and_create_nothing()
    {
        var (type, category, foreignCategory, aud, jur) = await ReferenceDataAsync();
        var editor = await SignInAsync("editorJUR");
        var token = await TokenAsync(editor, (await AccessDataset.CreateAsync(fixture)).Documents["D8"]);

        await CreateAsync(editor, token, "foreign-category", jur, foreignCategory, type, visibleToAll: true);
        await CreateAsync(editor, token, "unknown-direction", jur, category, type, visibleToAll: false, Guid.NewGuid());
        await CreateAsync(editor, token, "restricted-without-list", jur, category, type, visibleToAll: false);

        Assert.Null(await CreatedAsync("foreign-category"));
        Assert.Null(await CreatedAsync("unknown-direction"));
        Assert.Null(await CreatedAsync("restricted-without-list"));
    }

    [Fact]
    public async Task An_agent_cannot_create()
    {
        var (type, category, _, aud, _) = await ReferenceDataAsync();
        var editor = await SignInAsync("editorAUD");
        var token = await TokenAsync(editor, (await AccessDataset.CreateAsync(fixture)).Documents["D7"]);
        var agent = await SignInAsync("agentAUD");

        await CreateAsync(agent, token, "by-an-agent", aud, category, type, visibleToAll: true);

        Assert.Null(await CreatedAsync("by-an-agent"));
    }
}
