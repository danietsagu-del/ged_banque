using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The in-app notifications of a publication: every person who may see a new document (or a new version) finds it on the bell and on
/// the badge of its space in the sidebar, until they open it. Access requests count on the bell as well, and nobody is told about a
/// document they cannot see.
/// </summary>
public sealed class PublicationNotificationTests
{
    private static async Task<(HttpClient Client, Guid EmployeId)> SignInAsync(IsolatedHost host, string role, string direction = "AUD")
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
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>The badge written inside the sidebar link of a space, or null when the link has none.</summary>
    private static string? SpaceBadge(string html, string slug)
    {
        var link = Regex.Match(html, $"<a[^>]*href=\"/espace/{slug}\"[^>]*>(.*?)</a>", RegexOptions.Singleline);
        Assert.True(link.Success, $"No sidebar link to /espace/{slug}");
        var badge = Regex.Match(link.Groups[1].Value, "<span class=\"badge bg-danger[^\"]*\"[^>]*>(\\d+)</span>");
        return badge.Success ? badge.Groups[1].Value : null;
    }

    private static string? Bell(string html)
    {
        var badge = Regex.Match(html, "<span class=\"badge-count\">(\\d+)</span>");
        return badge.Success ? badge.Groups[1].Value : null;
    }

    private static async Task NotifyPublicationAsync(IsolatedHost host, Guid documentId, Guid? publisher, int? version = null)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<INotificationService>().NotifyPublicationAsync(documentId, publisher, version);
    }

    [Fact]
    public async Task A_publication_reaches_everybody_who_may_see_the_document_except_its_publisher_and_never_the_others()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note A");
        var (_, agentId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");
        var (_, adminId) = await SignInAsync(host, RoleNames.AdministrateurIT);

        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId);

        await using var db = host.NewContext();
        var told = await db.Notifications.AsNoTracking().Where(n => n.Type == TypeNotification.DocumentPublished).ToListAsync();
        Assert.Contains(told, n => n.DestinataireId == agentId && n.DocumentId == doc.DocumentId && !n.EstLue);
        Assert.Contains(told, n => n.DestinataireId == adminId);
        Assert.DoesNotContain(told, n => n.DestinataireId == doc.AuthorId); // the publisher knows
        Assert.Empty(await db.CourrielsSortants.AsNoTracking().ToListAsync()); // in-app only: no e-mail goes with a publication
    }

    [Fact]
    public async Task A_document_restricted_to_other_directions_is_not_announced_to_those_who_cannot_see_it()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note restreinte");
        var (_, outsideId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");
        var (_, adminId) = await SignInAsync(host, RoleNames.AdministrateurIT);
        await host.ScalarAsync<int>($"UPDATE Documents SET VisibleParTous = 0 WHERE Id = '{doc.DocumentId}'; SELECT 1");

        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId);

        await using var db = host.NewContext();
        var told = await db.Notifications.AsNoTracking().Select(n => n.DestinataireId).ToListAsync();
        Assert.DoesNotContain(outsideId, told);
        Assert.Contains(adminId, told); // an administrator sees every active document
    }

    [Fact]
    public async Task The_sidebar_badge_sits_on_the_space_of_the_type_and_the_bell_counts_everything_until_the_document_is_opened()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var first = await PublishedDocuments.CreateAsync(host, "Note 1");
        var second = await PublishedDocuments.CreateAsync(host, "Note 2");
        var (agent, _) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");

        var quiet = await PageAsync(agent, "/espace/procedures");
        Assert.Null(Bell(quiet));
        Assert.Null(SpaceBadge(quiet, "notes-de-service"));

        await NotifyPublicationAsync(host, first.DocumentId, first.AuthorId);
        await NotifyPublicationAsync(host, second.DocumentId, second.AuthorId);

        var page = await PageAsync(agent, "/espace/procedures");
        Assert.Equal("2", Bell(page));
        Assert.Equal("2", SpaceBadge(page, "notes-de-service")); // two new notes de service...
        Assert.Null(SpaceBadge(page, "procedures"));              // ...and nothing on the procedures

        // Opening a document reads its notification: the bell and the badge go down by one.
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/Documents/Details/{first.DocumentId}")).StatusCode);
        var after = await PageAsync(agent, "/espace/procedures");
        Assert.Equal("1", Bell(after));
        Assert.Equal("1", SpaceBadge(after, "notes-de-service"));
    }

    [Fact]
    public async Task A_document_published_in_a_space_created_later_is_counted_on_that_space()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var spaceId = Guid.NewGuid();
        await host.ScalarAsync<int>(
            "INSERT INTO TypesDocument (Id, Nom, CodeReference, Slug, EstEspaceDedie, DateCreation, LibellePluriel, Description, LibelleCreation, Icone, ManagedByHumanResources) " +
            $"VALUES ('{spaceId}', N'Contrats', N'CTR', N'contrats', 1, SYSDATETIME(), N'Contrats', N'x', N'Nouveau contrat', N'bi-folder', 0); SELECT 1");
        var doc = await PublishedDocuments.CreateAsync(host, "Contrat 1");
        await host.ScalarAsync<int>($"UPDATE Documents SET TypeDocumentId = '{spaceId}' WHERE Id = '{doc.DocumentId}'; SELECT 1");
        var (agent, _) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");

        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId);

        var page = await PageAsync(agent, "/espace/notes-de-service");
        Assert.Equal("1", SpaceBadge(page, "contrats"));
        Assert.Null(SpaceBadge(page, "notes-de-service"));
    }

    [Fact]
    public async Task A_new_version_updates_the_unread_notification_instead_of_adding_a_second_one()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note A");
        var (agent, agentId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");

        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId);
        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId, version: 2);

        await using var db = host.NewContext();
        var mine = await db.Notifications.AsNoTracking().Where(n => n.DestinataireId == agentId).ToListAsync();
        var one = Assert.Single(mine);
        Assert.Contains("v2", one.Titre);
        Assert.Equal("1", Bell(await PageAsync(agent, "/espace/notes-de-service")));

        // Once read, the next version is a new piece of news.
        await agent.GetAsync($"/Documents/Details/{doc.DocumentId}");
        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId, version: 3);
        Assert.Equal("1", Bell(await PageAsync(agent, "/espace/notes-de-service")));
        Assert.Equal(2, await db.Notifications.AsNoTracking().CountAsync(n => n.DestinataireId == agentId));
    }

    [Fact]
    public async Task A_document_that_becomes_blocked_leaves_no_number_behind_and_no_line_in_the_centre()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note secrète");
        var (agent, _) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");
        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId);
        Assert.Equal("1", Bell(await PageAsync(agent, "/espace/notes-de-service")));

        await host.ScalarAsync<int>($"UPDATE Documents SET EstBloque = 1 WHERE Id = '{doc.DocumentId}'; SELECT 1");

        var page = await PageAsync(agent, "/espace/notes-de-service");
        Assert.Null(Bell(page));
        Assert.Null(SpaceBadge(page, "notes-de-service"));
        var centre = await PageAsync(agent, "/Notifications");
        Assert.DoesNotContain("Note secrète", centre);
        Assert.Contains("aucune notification", centre);
    }

    [Fact]
    public async Task The_bell_counts_the_access_requests_to_process_and_they_leave_it_once_decided()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Archivée");
        var (admin, adminId) = await SignInAsync(host, RoleNames.AdministrateurIT);
        var (_, agentId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");

        Guid requestId;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var request = new DemandeAccesDocument
            {
                DocumentId = doc.DocumentId, DemandeurId = agentId, DateDemande = DateTime.Now, Motif = "besoin",
                Statut = StatutDemandeAcces.EnAttente, Numero = 1
            };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            requestId = request.Id;
            await scope.ServiceProvider.GetRequiredService<INotificationService>().NotifierNouvelleDemandeAsync(requestId);
        }

        // One request waiting + one new document announced to the administrator = 2 on the bell.
        await NotifyPublicationAsync(host, doc.DocumentId, doc.AuthorId);
        Assert.Equal("2", Bell(await PageAsync(admin, "/espace/notes-de-service")));

        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IAccessRequestLifecycle>()
                .DecideAsync(requestId, StatutDemandeAcces.Refusee, adminId, "non");

        Assert.Equal("1", Bell(await PageAsync(admin, "/espace/notes-de-service"))); // only the new document is left
    }

    [Fact]
    public async Task Reading_the_decisions_of_my_requests_clears_the_matching_notifications_of_the_bell()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Archivée");
        var (agent, agentId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var request = new DemandeAccesDocument
            {
                DocumentId = doc.DocumentId, DemandeurId = agentId, DateDemande = DateTime.Now, Motif = "besoin",
                Statut = StatutDemandeAcces.Refusee, DateTraitement = DateTime.Now, Numero = 1
            };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<INotificationService>().NotifierDecisionAsync(request.Id);
        }

        Assert.Equal("1", Bell(await PageAsync(agent, "/espace/notes-de-service")));

        // Entering the page is enough: no button to click, and the very page already shows the counters at zero.
        var page = await PageAsync(agent, "/Documents/MesDemandes");
        Assert.DoesNotContain("Marquer les décisions comme lues", page);
        Assert.DoesNotContain("Suivi de vos demandes de consultation", page);
        Assert.Null(Bell(page));

        Assert.Null(Bell(await PageAsync(agent, "/espace/notes-de-service")));
        await using var verification = host.NewContext();
        Assert.True(await verification.DemandesAcces.AsNoTracking().AllAsync(d => d.NotificationLue));
    }

    [Fact]
    public async Task Publishing_through_the_pages_announces_the_document_and_its_new_version_to_the_readers()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note A");
        var (agent, agentId) = await SignInAsync(host, RoleNames.AgentBancaire, "JUR");
        var (editor, _) = await SignInAsync(host, RoleNames.Editeur, "AUD");

        var form = await PageAsync(editor, $"/Documents/PublierNouvelleVersion/{doc.DocumentId}");
        var content = new MultipartFormDataContent
        {
            { new StringContent(Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value), "__RequestVerificationToken" },
            { new StringContent(doc.DocumentId.ToString()), "DocumentId" }
        };
        var file = new ByteArrayContent("%PDF-1.4 v2"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        content.Add(file, "Fichier", "v2.pdf");
        Assert.Equal(HttpStatusCode.Redirect, (await editor.PostAsync("/Documents/PublierNouvelleVersion", content)).StatusCode);

        await using var db = host.NewContext();
        var told = await db.Notifications.AsNoTracking()
            .Where(n => n.DestinataireId == agentId && n.Type == TypeNotification.DocumentPublished).ToListAsync();
        var one = Assert.Single(told);
        Assert.Contains("Nouvelle version publiée", one.Titre);

        Assert.Equal("1", SpaceBadge(await PageAsync(agent, "/espace/procedures"), "notes-de-service"));

        // The previous version is kept, archived, and still listed with its preview: only the new one is active.
        var versions = await db.Versions.AsNoTracking().Where(v => v.DocumentId == doc.DocumentId).OrderBy(v => v.NumeroVersion).ToListAsync();
        Assert.Equal([false, true], versions.Select(v => v.EstActive));
        var fiche = System.Net.WebUtility.HtmlDecode(await PageAsync(agent, $"/Documents/Details/{doc.DocumentId}"));
        foreach (var version in versions) Assert.Contains($"Previsualiser?versionId={version.Id}", fiche);
        Assert.Contains("Archivée", fiche);
        Assert.DoesNotContain("Télécharger", fiche); // an agent only previews
    }
}

public sealed class EditorPublishingTests
{
    [Fact]
    public async Task An_editor_publishes_a_document_in_every_dedicated_space_for_their_own_direction_and_is_offered_to_notify()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"editor-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, RoleNames.Editeur, "JUR");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        foreach (var (slug, code) in new[] { ("notes-de-service", "NSE"), ("procedures", "PRO") })
        {
            var list = await (await client.GetAsync($"/espace/{slug}")).Content.ReadAsStringAsync();
            Assert.Contains($"href=\"/espace/{slug}/Create\"", list); // the button is there

            var form = await (await client.GetAsync($"/espace/{slug}/Create")).Content.ReadAsStringAsync();
            var token = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            await using var db = host.NewContext();
            var category = await db.Categories.AsNoTracking().Where(c => c.TypeDocument.CodeReference == code).Select(c => c.Id).FirstAsync();
            var jur = await db.Directions.AsNoTracking().Where(d => d.Code == "JUR").Select(d => d.Id).SingleAsync();

            var title = $"Publié par l'éditeur {code}";
            var content = new MultipartFormDataContent
            {
                { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(title), "Titre" },
                { new StringContent(category.ToString()), "CategorieId" }, { new StringContent(jur.ToString()), "DirectionId" },
                { new StringContent("true"), "VisibleParTous" }
            };
            var file = new ByteArrayContent("%PDF-1.4 editor"u8.ToArray());
            file.Headers.ContentType = new("application/pdf");
            content.Add(file, "Fichier", "note.pdf");

            var response = await client.PostAsync($"/espace/{slug}/Create", content);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var after = WebUtility.HtmlDecode(await (await client.GetAsync(response.Headers.Location)).Content.ReadAsStringAsync());
            Assert.Contains("id=\"annonce-invitation\"", after);
            Assert.StartsWith(code + "-", (await db.Documents.AsNoTracking().SingleAsync(d => d.Titre == title)).Reference);
        }
    }

    [Fact]
    public async Task An_editor_has_the_print_and_the_excel_export_of_the_list_and_an_agent_has_neither()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;

        async Task<string> ListAsync(string role)
        {
            var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
            await GedFixture.CreateUserAsync(host.Services, email, role, "AUD");
            var client = host.Factory.CreateAppClient();
            Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
            return await (await client.GetAsync("/espace/notes-de-service")).Content.ReadAsStringAsync();
        }

        foreach (var role in new[] { RoleNames.Editeur, RoleNames.AdministrateurIT })
        {
            var page = await ListAsync(role);
            Assert.Contains("data-print", page);                    // « Imprimer la liste »
            Assert.Contains("/espace/notes-de-service/ExporterExcel", page); // « Exporter vers Excel »
        }

        var agent = await ListAsync(RoleNames.AgentBancaire);
        Assert.DoesNotContain("data-print", agent);
        Assert.DoesNotContain("ExporterExcel", agent);
    }
}
