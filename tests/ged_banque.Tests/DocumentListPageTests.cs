using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The page of a list of documents: its figures count what the person may see in the space (never what is hidden from them, and
/// whatever they typed in the filters), a document they have not opened is marked new until they open it, and the page keeps the
/// design rules (one main heading, no inline style, no link that leads nowhere).
/// </summary>
public sealed class DocumentListPageTests
{
    private static async Task<(HttpClient Client, Guid EmployeId)> SignInAsync(IsolatedHost host, string role, string direction)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, role, direction);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        await using var db = host.NewContext();
        return (client, (await db.Employes.AsNoTracking().SingleAsync(e => e.UtilisateurId == userId)).Id);
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static int Figure(string html, string label)
    {
        var match = Regex.Match(html, $"<p class=\"ged-eyebrow\">{Regex.Escape(label)}</p><p class=\"ged-list-stat__value\">(\\d+)</p>");
        Assert.True(match.Success, $"no figure \"{label}\"");
        return int.Parse(match.Groups[1].Value);
    }

    private static int NewMarks(string html) => Regex.Matches(html, "<span class=\"ged-tag-new\">Nouveau</span>").Count;

    [Fact]
    public async Task The_figures_count_what_the_person_may_see_whatever_the_filters_and_a_new_document_is_marked_until_opened()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var fresh = await PublishedDocuments.CreateAsync(host, "Note fraîche");
        var old = await PublishedDocuments.CreateAsync(host, "Note ancienne");
        var hidden = await PublishedDocuments.CreateAsync(host, "Note réservée");
        var withdrawn = await PublishedDocuments.CreateAsync(host, "Note retirée");
        await host.ScalarAsync<int>(
            $"UPDATE Documents SET Statut = {(int)StatutDocument.Archive}, DateArchivage = '2021-01-04', DatePublication = '2020-06-01' WHERE Id = '{old.DocumentId}';" +
            $" UPDATE Documents SET VisibleParTous = 0 WHERE Id = '{hidden.DocumentId}'; SELECT 1");
        var (agent, agentId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");

        using (var scope = host.Services.CreateScope())
        {
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
            await notifications.NotifyPublicationAsync(fresh.DocumentId, fresh.AuthorId);
            await notifications.NotifyPublicationAsync(withdrawn.DocumentId, withdrawn.AuthorId);
        }
        // Two unread notifications of the same document (an older row the merge never touched): still one document.
        await using (var db = host.NewContext())
        {
            db.Notifications.Add(new Notification
            {
                DestinataireId = agentId, Type = TypeNotification.DocumentPublished, Titre = "Ancienne", Message = "x", DocumentId = fresh.DocumentId
            });
            await db.SaveChangesAsync();
        }
        // Notified, then restricted to its own direction: the agent no longer sees it, so it is no longer counted.
        await host.ScalarAsync<int>($"UPDATE Documents SET VisibleParTous = 0 WHERE Id = '{withdrawn.DocumentId}'; SELECT 1");

        // A search that finds nothing: the figures still speak of the space.
        var filtered = await PageAsync(agent, "/espace/notes-de-service?MotCle=introuvable");
        Assert.Equal(1, Figure(filtered, "En ligne"));          // the restricted note of another direction is not counted
        Assert.Equal(1, Figure(filtered, "Archivés"));
        Assert.Equal(1, Figure(filtered, "Non lus pour vous")); // one document, however many notifications; never the withdrawn one
        Assert.Equal(1, Figure(filtered, "Publiés ce mois"));
        Assert.Contains("class=\"ged-list-empty\"", filtered);
        Assert.Contains("1 non lu(s) pour vous", filtered);

        // The figures are computed by the server, never read from the address.
        var forged = await PageAsync(agent, "/espace/notes-de-service?Summary.Online=999&Summary.UnreadForYou=9");
        Assert.Equal(1, Figure(forged, "En ligne"));
        Assert.Equal(1, Figure(forged, "Non lus pour vous"));

        var all = await PageAsync(agent, "/espace/notes-de-service");
        Assert.Equal(1, NewMarks(all)); // one row; the cards view is the same rows
        Assert.DoesNotContain("Note réservée", all);

        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/Documents/Details/{fresh.DocumentId}")).StatusCode);
        var read = await PageAsync(agent, "/espace/notes-de-service");
        Assert.Equal(0, Figure(read, "Non lus pour vous"));
        Assert.Equal(0, NewMarks(read));
        Assert.DoesNotContain("non lu(s)", read);
    }

    [Fact]
    public async Task The_figures_of_a_person_without_an_employee_record_show_nothing_unread()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        await using var scope = host.Services.CreateAsyncScope();
        var stats = scope.ServiceProvider.GetRequiredService<IDocumentListStats>();
        await using var db = host.NewContext();
        await PublishedDocuments.CreateAsync(host, "Note");

        var summary = await stats.ComputeAsync(db.Documents.AsNoTracking(), null, [], DateTime.Now);

        Assert.Equal(1, summary.Online);
        Assert.Equal(0, summary.UnreadForYou);
        Assert.Empty(summary.UnreadOnPage);
    }

    [Fact]
    public async Task The_list_has_one_main_heading_and_offers_the_table_or_the_cards()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        await PublishedDocuments.CreateAsync(host, "Note");
        var (admin, _) = await SignInAsync(host, RoleNames.AdministrateurIT, "AUD");

        foreach (var url in new[] { "/espace/notes-de-service", "/Documents" })
        {
            var html = await PageAsync(admin, url);
            Assert.Single(Regex.Matches(html, "<h1[ >]"));
            Assert.Contains("data-list-view-switch hidden", html); // shown by the script only
            Assert.Contains("data-list-view=\"table\"", html); // the table first, the cards are the same rows
            Assert.Contains("/js/pages/documents-view.js", html);
            Assert.DoesNotContain("href=\"#\"", html);
            // Enter in the search field presses the first submit button owned by the form in page order: the search, never the
            // export of the menu (owned by the form through form="..." and placed before it).
            int search = html.IndexOf("<button type=\"submit\" form=\"formRechercheDocuments\" hidden tabindex=\"-1\">Chercher</button>", StringComparison.Ordinal);
            int export = html.IndexOf("id=\"lienExportExcel\"", StringComparison.Ordinal);
            int form = html.IndexOf("id=\"formRechercheDocuments\"", StringComparison.Ordinal);
            Assert.True(search >= 0 && search < form && (export < 0 || search < export), $"search {search}, export {export}, form {form}");
        }
    }

    [Fact]
    public void The_list_view_carries_no_inline_style()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", "Documents", "Index.cshtml"));
        Assert.DoesNotContain("style=\"", text);
        Assert.DoesNotContain("<style", text);
    }
}
