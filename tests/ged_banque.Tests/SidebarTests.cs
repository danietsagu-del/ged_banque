using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The sidebar is split into folders that unfold: Documents (every space, the guide, the access requests), Paramétrage (categories,
/// directions, types) and Administration (users, dashboard, audit). Each folder shows only what the role may use, and
/// the one holding the current page is open.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class SidebarTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> SignInAsync(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role, "AUD");
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>The markup of one folder (from its panel to the next folder or the end of the menu), or null when it is not there.</summary>
    private static string? Folder(string html, string id)
    {
        var start = html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        if (start < 0) return null;
        var end = html.IndexOf("class=\"ged-nav-group\"", start, StringComparison.Ordinal);
        if (end < 0) end = html.IndexOf("</nav>", start, StringComparison.Ordinal);
        return html[start..end];
    }

    private static bool IsOpen(string html, string id) => html.Contains($"class=\"collapse show\" id=\"{id}\"", StringComparison.Ordinal);

    [Fact]
    public async Task An_administrator_gets_three_folders_each_holding_its_own_links()
    {
        var html = await PageAsync(await SignInAsync(RoleNames.AdministrateurIT), "/espace/notes-de-service");

        var documents = Folder(html, "navGroupDocuments")!;
        Assert.Contains("href=\"/espace/notes-de-service\"", documents);
        Assert.Contains("href=\"/espace/procedures\"", documents);
        Assert.Contains("href=\"/GuideUtilisation\"", documents);
        Assert.Contains("href=\"/DemandesAcces\"", documents); // the access requests are not an administration page: every role has its entry in Documents
        Assert.DoesNotContain("href=\"/Direction\"", documents);

        var settings = Folder(html, "navGroupParametrage")!;
        foreach (var link in new[] { "/Categorie", "/Direction", "/TypeDocument" })
            Assert.Contains($"href=\"{link}\"", settings);
        Assert.DoesNotContain("href=\"/User\"", settings);

        var administration = Folder(html, "navGroupAdministration")!;
        foreach (var link in new[] { "/User", "/Supervision", "/AuditLog", "/Conformite" })
            Assert.Contains($"href=\"{link}\"", administration);
        Assert.DoesNotContain("href=\"/DemandesAcces\"", administration);
        Assert.DoesNotContain("href=\"/Categorie\"", administration);

        // On a documents page, the Documents folder is the open one.
        Assert.True(IsOpen(html, "navGroupDocuments"));
        Assert.False(IsOpen(html, "navGroupParametrage"));
        Assert.False(IsOpen(html, "navGroupAdministration"));
    }

    [Theory]
    [InlineData("/Direction", "navGroupParametrage")]
    [InlineData("/TypeDocument", "navGroupParametrage")]
    [InlineData("/DemandesAcces", "navGroupDocuments")]
    [InlineData("/Supervision", "navGroupAdministration")]
    [InlineData("/User", "navGroupAdministration")]
    [InlineData("/AuditLog", "navGroupAdministration")]
    [InlineData("/Conformite", "navGroupAdministration")]
    public async Task The_folder_holding_the_current_page_is_the_open_one(string url, string openFolder)
    {
        var html = await PageAsync(await SignInAsync(RoleNames.AdministrateurIT), url);

        foreach (var id in new[] { "navGroupDocuments", "navGroupParametrage", "navGroupAdministration" })
            Assert.Equal(id == openFolder, IsOpen(html, id));
    }

    [Fact]
    public async Task The_profile_page_opens_the_documents_folder_and_marks_no_user_link()
    {
        var html = await PageAsync(await SignInAsync(RoleNames.AdministrateurIT), "/User/EditProfile");

        Assert.True(IsOpen(html, "navGroupDocuments"));
        Assert.False(IsOpen(html, "navGroupAdministration"));
        Assert.DoesNotContain("ged-nav-sublink active", Folder(html, "navGroupAdministration")!); // "Utilisateurs" is not the profile
    }

    [Theory]
    [InlineData(RoleNames.AgentBancaire)]
    [InlineData(RoleNames.HumanResources)]
    public async Task Agents_and_human_resources_only_get_the_documents_folder(string role)
    {
        var html = await PageAsync(await SignInAsync(role), "/espace/notes-de-service");

        var documents = Folder(html, "navGroupDocuments")!;
        Assert.Contains("href=\"/espace/notes-de-service\"", documents);
        Assert.Contains("href=\"/GuideUtilisation\"", documents);
        Assert.Contains("Mes demandes d'accès", documents);
        Assert.Null(Folder(html, "navGroupParametrage"));
        Assert.Null(Folder(html, "navGroupAdministration"));
    }

    [Fact]
    public async Task An_editor_only_gets_the_documents_folder_and_cannot_open_the_users_page()
    {
        var editor = await SignInAsync(RoleNames.Editeur);
        var html = await PageAsync(editor, "/espace/notes-de-service");

        Assert.Null(Folder(html, "navGroupParametrage"));
        Assert.Null(Folder(html, "navGroupAdministration")); // Administration is for the administrator alone
        Assert.True(IsOpen(html, "navGroupDocuments"));
        Assert.DoesNotContain("href=\"/User\"", html);
        Assert.DoesNotContain("href=\"/Supervision\"", html);
        Assert.DoesNotContain("href=\"/AuditLog\"", html);
        Assert.DoesNotContain("href=\"/Conformite\"", html);

        // Accounts are managed by administrators only: the page itself is refused, not only its link.
        var users = await editor.GetAsync("/User");
        Assert.True(users.StatusCode == HttpStatusCode.Redirect && users.Headers.Location!.OriginalString.Contains("AccessDenied"));
    }

    [Fact]
    public async Task A_document_type_created_later_appears_under_documents_by_itself()
    {
        var slug = "contrats-" + Guid.NewGuid().ToString("N")[..6];
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.TypesDocument.Add(new TypeDocument
            {
                Nom = "Contrat " + slug, CodeReference = "C" + slug[^5..].ToUpperInvariant(), Slug = slug, EstEspaceDedie = true,
                LibellePluriel = "Contrats " + slug
            });
            await db.SaveChangesAsync();
        }

        var html = await PageAsync(await SignInAsync(RoleNames.AgentBancaire), "/espace/notes-de-service");

        var documents = Folder(html, "navGroupDocuments")!;
        Assert.Contains($"href=\"/espace/{slug}\"", documents);
        Assert.Contains("Contrats " + slug, documents);
    }
}
