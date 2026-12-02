using Microsoft.EntityFrameworkCore;
using ged_banque.Models;
using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The document page and its preview keep the design rules (no inline style, one main heading that carries the title) and keep
/// their contracts: the page still links to the preview, and the preview still renders the viewer root (and no reading
/// declaration: that feature is gone).
/// </summary>
public sealed class DocumentPageDesignTests
{
    private static string View(string file) => File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", "Documents", file));

    private static async Task<HttpClient> SignInAdminAsync(IsolatedHost host)
    {
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    [Theory]
    [InlineData("Details.cshtml")]
    [InlineData("Previsualiser.cshtml")]
    public void The_two_views_carry_no_inline_style(string file)
    {
        var text = View(file);
        Assert.DoesNotContain("style=\"", text);
        Assert.DoesNotContain("<style", text);
    }

    [Fact]
    public async Task The_document_page_has_one_main_heading_with_the_title_and_still_links_to_the_preview()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note de service du test");
        var admin = await SignInAdminAsync(host);

        var response = await admin.GetAsync($"/Documents/Details/{doc.DocumentId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        var headings = Regex.Matches(html, "<h1[ >]");
        Assert.Single(headings);
        Assert.Matches(@"<h1[^>]*>\s*Note de service du test\s*</h1>", html);
        Assert.Contains("/Documents/Previsualiser?versionId=", html);
    }

    [Fact]
    public async Task Opening_the_document_reads_the_version_in_force_even_when_a_higher_version_is_not_active()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note à deux versions");
        Guid active;
        await using (var db = host.NewContext())
        {
            active = (await db.Versions.AsNoTracking().SingleAsync(v => v.DocumentId == doc.DocumentId)).Id;
            // A recovered file attached as a historical version: a higher number, never active.
            db.Versions.Add(new VersionDocument
            {
                DocumentId = doc.DocumentId, NumeroVersion = 2, EstActive = false, DateDebutValidite = DateTime.Now, CheminFichier = "document/x/b.pdf"
            });
            await db.SaveChangesAsync();
        }
        var admin = await SignInAdminAsync(host);

        var html = WebUtility.HtmlDecode(await (await admin.GetAsync($"/Documents/Details/{doc.DocumentId}")).Content.ReadAsStringAsync());

        var open = Regex.Match(html, "<a [^>]*href=\"[^\"]*versionId=([0-9a-f-]{36})\"[^>]*>\\s*<i class=\"bi bi-eye\"[^>]*></i> Ouvrir le document");
        Assert.True(open.Success, "no « Ouvrir le document » link");
        Assert.Equal(active, Guid.Parse(open.Groups[1].Value));
    }

    [Fact]
    public async Task An_agent_sees_the_document_page_without_any_editing_or_administration_action()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note pour un agent");
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, "JUR");
        var agent = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(agent, email, GedFixture.TestPassword)).StatusCode);

        var response = await agent.GetAsync($"/Documents/Details/{doc.DocumentId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Single(Regex.Matches(html, "<h1[ >]"));
        foreach (var action in new[] { "/Archiver", "/Desarchiver", "/Debloquer", "/PublierNouvelleVersion", "/Annoncer" })
        {
            Assert.DoesNotContain(action, html);
        }
    }

    [Fact]
    public async Task The_preview_still_renders_the_viewer_root_and_no_reading_declaration()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Aperçu du test");
        var versionId = await host.ScalarAsync<Guid>($"SELECT Id FROM Versions WHERE DocumentId = '{doc.DocumentId}'");
        var admin = await SignInAdminAsync(host);

        var response = await admin.GetAsync($"/Documents/Previsualiser?versionId={versionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Single(Regex.Matches(html, "<h1[ >]"));
        Assert.Contains("data-ged-viewer", html);
        Assert.Contains("ged-viewer__pages", html);
        Assert.DoesNotContain("data-ged-read-ack", html); // no "J'ai lu et compris" block any more
    }
}
