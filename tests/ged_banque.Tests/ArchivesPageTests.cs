using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The lists show the documents ONLINE only; an archived document is found in its own "Archives" page (same search, same access
/// rules), reached from the sidebar and from a switch above each list.
/// </summary>
public sealed class ArchivesPageTests
{
    private const string Space = "/espace/notes-de-service";

    private static async Task<HttpClient> SignInAsync(IsolatedHost host, string role)
    {
        var email = $"arch-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, role, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    // The text of the link of the switch that is marked as the current page.
    private static string CurrentMode(string html)
    {
        var nav = Regex.Match(html, "<nav class=\"ged-list-modes\".*?</nav>", RegexOptions.Singleline).Value;
        var link = Regex.Match(nav, "<a[^>]*aria-current=\"page\"[^>]*>(.*?)</a>", RegexOptions.Singleline);
        return Regex.Replace(link.Groups[1].Value, "<[^>]+>", "").Trim();
    }

    private static async Task<(string Online, string Archived)> TwoDocumentsAsync(IsolatedHost host)
    {
        var online = await PublishedDocuments.CreateAsync(host, "Titre en ligne alpha");
        var archived = await PublishedDocuments.CreateAsync(host, "Titre archive bravo");
        await host.ScalarAsync<int>(
            $"UPDATE Documents SET Statut = {(int)StatutDocument.Archive}, DateArchivage = SYSDATETIME() WHERE Id = '{archived.DocumentId}'; SELECT 1");
        return ("Titre en ligne alpha", "Titre archive bravo");
    }

    [Fact]
    public async Task The_list_shows_the_documents_online_only_and_the_archives_page_the_archived_ones()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (online, archived) = await TwoDocumentsAsync(host);
        var admin = await SignInAsync(host, RoleNames.AdministrateurIT);

        var list = await PageAsync(admin, Space);
        Assert.Contains(online, list);
        Assert.DoesNotContain(archived, list);

        var archives = await PageAsync(admin, Space + "/Archives");
        Assert.Contains(archived, archives);
        Assert.DoesNotContain(online, archives);

        // The query string cannot bring an archived document back into the list.
        Assert.DoesNotContain(archived, await PageAsync(admin, Space + "?Statut=Archive"));
        Assert.DoesNotContain(archived, await PageAsync(admin, Space + "?Archives=true"));

        // The page of every space together has its own address too.
        Assert.Contains(archived, await PageAsync(admin, "/Documents/Archives"));
        Assert.DoesNotContain(archived, await PageAsync(admin, "/Documents"));
    }

    [Fact]
    public async Task Each_list_has_the_switch_between_online_and_archives_and_the_archives_page_offers_no_publication()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await SignInAsync(host, RoleNames.AdministrateurIT);

        var list = await PageAsync(admin, Space);
        Assert.Contains("aria-label=\"Documents en ligne ou archivés\"", list);
        Assert.Equal("En ligne", CurrentMode(list));
        Assert.Contains("href=\"/espace/notes-de-service/Create\"", list); // the list offers the publication
        Assert.Contains("Archiver la sélection", list);                      // and the archiving of a selection
        Assert.Contains("/espace/notes-de-service/Archives", list);

        var archives = await PageAsync(admin, Space + "/Archives");
        Assert.Equal("Archives", CurrentMode(archives));
        Assert.DoesNotContain("Archiver la sélection", archives);            // nothing is archived from the archives
        Assert.DoesNotContain("href=\"/espace/notes-de-service/Create\"", archives); // nor published
        Assert.Contains("name=\"Archives\"", archives);                     // the search and the export stay on the archives
    }

    [Fact]
    public async Task The_sidebar_has_an_archives_entry_for_every_role_and_the_agent_finds_an_archived_document_there()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (online, archived) = await TwoDocumentsAsync(host);

        foreach (var role in new[] { RoleNames.AgentBancaire, RoleNames.Editeur, RoleNames.HumanResources, RoleNames.AdministrateurIT })
        {
            var client = await SignInAsync(host, role);
            var page = await PageAsync(client, Space);
            Assert.Contains("href=\"/Documents/Archives\"", page);

            var archives = await PageAsync(client, "/Documents/Archives");
            Assert.True(archives.Contains(archived), $"{role} does not find the archived document in the archives");
            Assert.False(archives.Contains(online), $"{role} finds a document online in the archives");
        }
    }

    [Fact]
    public async Task The_export_follows_the_page_it_is_started_from()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (online, archived) = await TwoDocumentsAsync(host);
        var admin = await SignInAsync(host, RoleNames.AdministrateurIT);

        string fromList = await admin.GetStringAsync(Space + "/ExporterExcel");
        Assert.Contains(online, fromList);
        Assert.DoesNotContain(archived, fromList);

        string fromArchives = await admin.GetStringAsync(Space + "/ExporterExcel?Archives=true");
        Assert.Contains(archived, fromArchives);
        Assert.DoesNotContain(online, fromArchives);
    }
}
