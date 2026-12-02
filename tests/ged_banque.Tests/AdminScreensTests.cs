using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The administrator screens: "Déverrouiller" only for a locked account, and the refusal of an access request in a pop-up.</summary>
public sealed class AdminScreensTests
{
    private static async Task<HttpClient> SignInAdminAsync(IsolatedHost host)
    {
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    [Fact]
    public async Task The_unlock_item_is_offered_only_for_an_account_that_is_locked_right_now()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await SignInAdminAsync(host);
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, "AUD");
        await using var db = host.NewContext();
        var employeId = (await db.Employes.AsNoTracking().SingleAsync(e => e.UtilisateurId == userId)).Id;

        var normal = WebUtility.HtmlDecode(await (await admin.GetAsync("/User")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Déverrouiller", normal);
        Assert.DoesNotContain(">Verrouillé<", normal);

        // Locked for an hour: the badge and the item appear.
        await host.ScalarAsync<int>($"UPDATE AspNetUsers SET LockoutEnd = DATEADD(hour, 1, SYSDATETIMEOFFSET()) WHERE Id = '{userId}'; SELECT 1");
        var locked = WebUtility.HtmlDecode(await (await admin.GetAsync("/User")).Content.ReadAsStringAsync());
        Assert.Contains("Déverrouiller", locked);
        Assert.Contains(">Verrouillé<", locked);
        Assert.Contains($"employeId={employeId}", locked);

        // A lock that has ended is no lock: nothing to unlock.
        await host.ScalarAsync<int>($"UPDATE AspNetUsers SET LockoutEnd = DATEADD(hour, -1, SYSDATETIMEOFFSET()) WHERE Id = '{userId}'; SELECT 1");
        var over = WebUtility.HtmlDecode(await (await admin.GetAsync("/User")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Déverrouiller", over);
    }

    [Fact]
    public async Task The_refusal_reason_is_typed_in_a_pop_up_with_a_cross_and_is_sent_to_the_requester()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Archivée");
        var admin = await SignInAdminAsync(host);
        var agentEmail = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        var agentUser = await GedFixture.CreateUserAsync(host.Services, agentEmail, RoleNames.AgentBancaire, "JUR");
        await using var db = host.NewContext();
        var agentId = (await db.Employes.AsNoTracking().SingleAsync(e => e.UtilisateurId == agentUser)).Id;
        var request = new DemandeAccesDocument
        {
            DocumentId = doc.DocumentId, DemandeurId = agentId, DateDemande = DateTime.Now, Motif = "besoin",
            Statut = StatutDemandeAcces.EnAttente, Numero = 1
        };
        db.DemandesAcces.Add(request);
        await db.SaveChangesAsync();

        var page = WebUtility.HtmlDecode(await (await admin.GetAsync("/DemandesAcces")).Content.ReadAsStringAsync());

        // The row holds a button that opens the pop-up, not a text field; the single field of the page is inside the pop-up.
        Assert.Contains($"data-refuse-url=\"/DemandesAcces/Refuser/{request.Id}\"", page);
        Assert.Single(Regex.Matches(page, "name=\"motifDecision\""));
        var modal = page[page.IndexOf("id=\"refus-demande\"", StringComparison.Ordinal)..];
        Assert.Contains("data-bs-dismiss=\"modal\"", modal);          // the cross
        Assert.Contains("class=\"btn-close\"", modal);
        Assert.Contains("name=\"motifDecision\"", modal);
        Assert.Contains("demandes-refus.js", page);
        Assert.DoesNotContain("Motif du refus (transmis au demandeur)", page); // the old inline field is gone

        // The administrator's list wears the same card and spaced table as the pages of the other roles ("Mes demandes d'accès").
        Assert.Contains("ged-card ged-requests", page);
        Assert.Contains("class=\"ged-table", page);
        Assert.DoesNotContain("table-sm", page);

        // The pop-up form posts to the address of the button, with its token.
        var token = Regex.Match(modal, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var posted = await admin.PostAsync($"/DemandesAcces/Refuser/{request.Id}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["motifDecision"] = "Document hors périmètre"
        }));
        Assert.Equal(HttpStatusCode.Redirect, posted.StatusCode);

        await using var check = host.NewContext();
        var refused = await check.DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == request.Id);
        Assert.Equal(StatutDemandeAcces.Refusee, refused.Statut);
        Assert.Equal("Document hors périmètre", refused.MotifDecision);
    }

    [Fact]
    public async Task The_document_list_ends_with_status_then_visibility_and_the_rows_of_the_lists_light_up_under_the_cursor()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note A");
        var admin = await SignInAdminAsync(host);

        var list = WebUtility.HtmlDecode(await (await admin.GetAsync("/espace/notes-de-service")).Content.ReadAsStringAsync());
        int date = list.IndexOf("<th>Date de publication</th>", StringComparison.Ordinal);
        int status = list.IndexOf("<th>Statut</th>", StringComparison.Ordinal);
        int visibility = list.IndexOf("<th>Visibilité</th>", StringComparison.Ordinal);
        Assert.True(date > 0 && date < status && status < visibility, "Columns must end: date, statut, visibilité, then the button");
        Assert.True(list.IndexOf("<th>Catégorie</th>", StringComparison.Ordinal) < status);
        Assert.Contains("ged-row-hover", list);

        var fiche = await (await admin.GetAsync($"/Documents/Details/{doc.DocumentId}")).Content.ReadAsStringAsync();
        Assert.Contains("table table-sm ged-row-hover", fiche); // the versions

        var css = await (await admin.GetAsync("/css/site.css")).Content.ReadAsStringAsync();
        Assert.Contains(".ged-row-hover > tbody > tr:hover > * { --bs-table-bg-state: var(--surface-3); }", css);
    }

    private static string? CardCount(string page, string label)
    {
        var card = Regex.Match(page, "<p class=\"ged-dash-kpi__value\">(\\d+)</p>\\s*(?:<a[^>]*>|<p[^>]*>)" + Regex.Escape(label) + "<");
        return card.Success ? card.Groups[1].Value : null;
    }

    [Fact]
    public async Task The_dashboard_counts_the_documents_of_every_type_a_new_type_included_whatever_the_codes()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var first = await PublishedDocuments.CreateAsync(host, "Note A");
        var second = await PublishedDocuments.CreateAsync(host, "Note B");
        var admin = await SignInAdminAsync(host);

        var typeId = Guid.NewGuid();
        await host.ScalarAsync<int>(
            "INSERT INTO TypesDocument (Id, Nom, CodeReference, Slug, EstEspaceDedie, DateCreation, LibellePluriel, Description, LibelleCreation, Icone, ManagedByHumanResources) " +
            $"VALUES ('{typeId}', N'Contrat', N'CTR', N'contrat', 1, SYSDATETIME(), N'Contrats', N'x', N'Nouveau contrat', N'bi-folder', 0); SELECT 1");
        var page = WebUtility.HtmlDecode(await (await admin.GetAsync("/Supervision")).Content.ReadAsStringAsync());
        Assert.Equal("2", CardCount(page, "Notes de service"));
        Assert.Equal("0", CardCount(page, "Contrats"));   // the new type already has its card, empty
        Assert.Contains("href=\"/espace/contrat\"", page); // linked to its space

        await host.ScalarAsync<int>($"UPDATE Documents SET TypeDocumentId = '{typeId}' WHERE Id = '{second.DocumentId}'; SELECT 1");
        page = WebUtility.HtmlDecode(await (await admin.GetAsync("/Supervision")).Content.ReadAsStringAsync());
        Assert.Equal("1", CardCount(page, "Notes de service"));
        Assert.Equal("1", CardCount(page, "Contrats"));

        // Changing the reference code of a type does not make its count fall to zero.
        await host.ScalarAsync<int>("UPDATE TypesDocument SET CodeReference = N'NOTE-X' WHERE CodeReference = N'NSE'; SELECT 1");
        page = WebUtility.HtmlDecode(await (await admin.GetAsync("/Supervision")).Content.ReadAsStringAsync());
        Assert.Equal("1", CardCount(page, "Notes de service"));
        _ = first;
    }
}
