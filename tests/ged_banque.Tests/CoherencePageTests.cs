using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1: the coherence page is admin-only, shows the whole inventory by pages, and its actions are POST + anti-forgery.</summary>
[Collection(GedCollection.Name)]
public sealed class CoherencePageTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private async Task<(HttpClient Client, string Token)> AdminAsync()
    {
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        return (client, Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    }

    [Fact]
    public async Task The_inventory_has_no_limit_and_is_shown_by_pages_of_fifty()
    {
        var (client, _) = await AdminAsync();
        foreach (var space in new[] { "document", "archive", "quarantaine", "temporaire" })
            if (Directory.Exists(Path.Combine(Root, space))) Directory.Delete(Path.Combine(Root, space), recursive: true); // a known inventory
        var folder = Path.Combine(Root, "archive", "stray");
        Directory.CreateDirectory(folder);
        for (var i = 1; i <= 260; i++) await File.WriteAllTextAsync(Path.Combine(folder, $"f{i:D3}.pdf"), "x");

        var first = await (await client.GetAsync("/Supervision/Coherence")).Content.ReadAsStringAsync();
        var last = await (await client.GetAsync("/Supervision/Coherence?pa=6")).Content.ReadAsStringAsync();

        Assert.Contains("f001.pdf", first);
        Assert.DoesNotContain("f051.pdf", first);       // page 1 holds 50
        Assert.Contains("f260.pdf", last);              // the 260th file is reachable: nothing is cut at 200
        Assert.Contains("Page 6 / 6", last);
    }

    [Fact]
    public async Task A_non_administrator_cannot_open_the_page_or_use_its_actions()
    {
        var email = $"ed-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.Editeur, "AUD");
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/Supervision/Coherence")).StatusCode);
        var post = await client.PostAsync("/Supervision/MettreEnQuarantaine", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["chemin"] = "document/x/y.pdf" }));
        // Not the success redirect back to the page: an editor is sent to the access-denied page instead.
        Assert.DoesNotContain("/Supervision/Coherence", post.Headers.Location?.OriginalString ?? string.Empty);
    }

    [Fact]
    public async Task Repair_through_the_page_fixes_the_path_and_a_post_without_a_token_is_refused()
    {
        var (client, token) = await AdminAsync();
        var d = await AccessDataset.CreateAsync(fixture);
        var documentId = d.Documents["D1"];
        var real = $"archive/{documentId}/real.pdf";
        Directory.CreateDirectory(Path.Combine(Root, "archive", documentId.ToString()));
        await File.WriteAllTextAsync(Path.Combine(Root, "archive", documentId.ToString(), "real.pdf"), "%PDF-1.4 x");
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Versions.SingleAsync(v => v.Id == d.Versions["D1"])).CheminFichier = $"document/{documentId}/real.pdf";
            await db.SaveChangesAsync();
        }

        var noToken = await client.PostAsync("/Supervision/Reparer", new FormUrlEncodedContent(new Dictionary<string, string> { ["versionId"] = d.Versions["D1"].ToString() }));
        Assert.NotEqual(HttpStatusCode.Redirect, noToken.StatusCode);

        var ok = await client.PostAsync("/Supervision/Reparer", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["versionId"] = d.Versions["D1"].ToString() }));
        Assert.Equal(HttpStatusCode.Redirect, ok.StatusCode);

        using var scope2 = fixture.Services.CreateScope();
        Assert.Equal(real, (await scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>().Versions.AsNoTracking().SingleAsync(v => v.Id == d.Versions["D1"])).CheminFichier);
    }
}
