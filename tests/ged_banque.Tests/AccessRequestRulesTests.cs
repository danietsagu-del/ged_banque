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
/// Plan item 1.1 (PR 4): the rules of an access request (one pending request per document and user, delay after a
/// refusal, caps), "My requests" for editors, no leak of a document the recipient can no longer see.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class AccessRequestRulesTests(GedFixture fixture) : IAsyncLifetime
{
    private static int _nextNumber = 500_000;

    public Task InitializeAsync() => fixture.ResetAsync();

    // The clock of the application (West Central Africa, set by the host), never the one of the machine: the tests do not depend on
    // the time zone of the computer or of the CI runner.
    private DateTime Now => fixture.Factory.Clock.GetLocalNow().DateTime;

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(HttpClient Client, Guid EmployeId)> SignInAsync(string role, string direction)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, role, direction);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (client, (await db.Employes.SingleAsync(e => e.UtilisateurId == userId)).Id);
    }

    private async Task<Guid> ArchivedDocumentAsync(string owner = "AUD")
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var category = await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id);
        var author = await db.Employes.FirstAsync();
        var direction = await db.Directions.SingleAsync(d => d.Code == owner);

        var reference = "RQ-" + Guid.NewGuid().ToString("N")[..8];
        var document = new Document
        {
            Reference = reference, Titre = "Titre-" + reference, DatePublication = Now, EmployeId = author.Id,
            DirectionId = direction.Id, CategorieId = category.Id, TypeDocumentId = type.Id,
            Statut = StatutDocument.Archive, DateArchivage = Now
        };
        db.Documents.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    }

    private static async Task<string> TokenAsync(HttpClient client, Guid decoyArchivedDocumentId)
    {
        var html = await (await client.GetAsync($"/Documents/Details/{decoyArchivedDocumentId}")).Content.ReadAsStringAsync();
        return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    private static Task<HttpResponseMessage> RequestAsync(HttpClient client, string token, Guid documentId) =>
        client.PostAsync("/Documents/DemandeAcces", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["DocumentId"] = documentId.ToString(), ["Motif"] = "Besoin de consultation", ["__RequestVerificationToken"] = token
        }));

    private async Task<List<DemandeAccesDocument>> RequestsAsync(Guid requesterId, Guid? documentId = null)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.DemandesAcces.AsNoTracking()
            .Where(d => d.DemandeurId == requesterId && (documentId == null || d.DocumentId == documentId))
            .ToListAsync();
    }

    private async Task<Guid> SeedRequestAsync(
        Guid documentId, Guid requesterId, StatutDemandeAcces status, DateTime requestedAt, DateTime? processedAt = null)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = new DemandeAccesDocument
        {
            DocumentId = documentId, DemandeurId = requesterId, DateDemande = requestedAt, Motif = "seed",
            Statut = status, DateTraitement = processedAt, Numero = Interlocked.Increment(ref _nextNumber)
        };
        db.DemandesAcces.Add(request);
        await db.SaveChangesAsync();
        return request.Id;
    }

    [Fact]
    public async Task A_second_request_for_the_same_document_while_one_is_pending_creates_nothing()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var decoy = await ArchivedDocumentAsync();
        var target = await ArchivedDocumentAsync();
        var token = await TokenAsync(agent, decoy);

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await RequestAsync(agent, token, target)).StatusCode);

        Assert.Single(await RequestsAsync(agentId, target));
    }

    [Fact]
    public async Task Concurrent_submissions_create_exactly_one_pending_request()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var decoy = await ArchivedDocumentAsync();
        var target = await ArchivedDocumentAsync();
        var token = await TokenAsync(agent, decoy);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => RequestAsync(agent, token, target)));

        var requests = await RequestsAsync(agentId, target);
        Assert.Equal(1, requests.Count(r => r.Statut == StatutDemandeAcces.EnAttente));
        Assert.Single(requests);
    }

    [Fact]
    public async Task After_a_refusal_a_new_request_is_possible_only_after_the_delay()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var decoy = await ArchivedDocumentAsync();
        var target = await ArchivedDocumentAsync();
        var token = await TokenAsync(agent, decoy);
        var now = Now;

        var refused = await SeedRequestAsync(target, agentId, StatutDemandeAcces.Refusee, now.AddHours(-2), now.AddHours(-1));
        await RequestAsync(agent, token, target);
        Assert.Single(await RequestsAsync(agentId, target)); // one hour after the refusal: too early

        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.DemandesAcces.SingleAsync(d => d.Id == refused)).DateTraitement = Now.AddHours(-25);
            await db.SaveChangesAsync();
        }

        await RequestAsync(agent, token, target);
        var requests = await RequestsAsync(agentId, target);
        Assert.Equal(2, requests.Count);
        Assert.Equal(1, requests.Count(r => r.Statut == StatutDemandeAcces.EnAttente));
    }

    [Fact]
    public async Task The_number_of_pending_requests_per_user_is_capped()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var decoy = await ArchivedDocumentAsync();
        var token = await TokenAsync(agent, decoy);
        for (var i = 0; i < 10; i++)
            await SeedRequestAsync(await ArchivedDocumentAsync(), agentId, StatutDemandeAcces.EnAttente, Now.AddDays(-2));

        var target = await ArchivedDocumentAsync();
        await RequestAsync(agent, token, target);

        Assert.Empty(await RequestsAsync(agentId, target));
    }

    [Fact]
    public async Task The_number_of_requests_per_day_is_capped()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var decoy = await ArchivedDocumentAsync();
        var token = await TokenAsync(agent, decoy);
        var morning = Now.Date.AddMinutes(1);
        for (var i = 0; i < 30; i++)
            await SeedRequestAsync(await ArchivedDocumentAsync(), agentId, StatutDemandeAcces.Refusee, morning, morning);

        var target = await ArchivedDocumentAsync();
        await RequestAsync(agent, token, target);

        Assert.Empty(await RequestsAsync(agentId, target));
    }

    [Fact]
    public async Task The_database_itself_refuses_two_pending_requests_of_one_user_on_one_document()
    {
        var (_, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var document = await ArchivedDocumentAsync();
        await SeedRequestAsync(document, agentId, StatutDemandeAcces.EnAttente, Now);

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            SeedRequestAsync(document, agentId, StatutDemandeAcces.EnAttente, Now));

        // A finished request does not count: history can hold many.
        await SeedRequestAsync(document, agentId, StatutDemandeAcces.Refusee, Now.AddDays(-3), Now.AddDays(-3));
    }

    [Fact]
    public async Task Editors_have_the_my_requests_menu_and_can_file_a_request_for_another_direction()
    {
        var (editor, editorId) = await SignInAsync(RoleNames.Editeur, "JUR");

        var home = WebUtility.HtmlDecode(await (await editor.GetAsync("/Documents/MesDemandes")).Content.ReadAsStringAsync());
        Assert.Contains("Mes demandes d'accès", home);

        var decoy = await ArchivedDocumentAsync("AUD");
        var target = await ArchivedDocumentAsync("AUD");
        var token = await TokenAsync(editor, decoy);
        await RequestAsync(editor, token, target);
        Assert.Single(await RequestsAsync(editorId, target));
    }

    [Fact]
    public async Task My_requests_withholds_the_title_of_a_document_that_became_blocked_or_inactive()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var visible = await ArchivedDocumentAsync();
        var blocked = await ArchivedDocumentAsync();
        var inactive = await ArchivedDocumentAsync();
        await SeedRequestAsync(visible, agentId, StatutDemandeAcces.Refusee, Now.AddDays(-3), Now.AddDays(-3));
        await SeedRequestAsync(blocked, agentId, StatutDemandeAcces.Refusee, Now.AddDays(-3), Now.AddDays(-3));
        await SeedRequestAsync(inactive, agentId, StatutDemandeAcces.Refusee, Now.AddDays(-3), Now.AddDays(-3));

        string titleOf(Guid id)
        {
            using var scope = fixture.Services.CreateScope();
            return scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Documents.Single(d => d.Id == id).Titre;
        }

        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Documents.SingleAsync(d => d.Id == blocked)).EstBloque = true;
            (await db.Documents.SingleAsync(d => d.Id == inactive)).EstActif = false;
            await db.SaveChangesAsync();
        }

        var html = await (await agent.GetAsync("/Documents/MesDemandes")).Content.ReadAsStringAsync();
        Assert.Contains(titleOf(visible), html);
        Assert.DoesNotContain(titleOf(blocked), html);
        Assert.DoesNotContain(titleOf(inactive), html);
        Assert.Contains("Document indisponible", html);
    }

    [Fact]
    public async Task A_decision_notification_does_not_name_a_document_the_recipient_can_no_longer_see()
    {
        var (_, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var stillVisible = await ArchivedDocumentAsync();
        var lost = await ArchivedDocumentAsync();
        var visibleRequest = await SeedRequestAsync(stillVisible, agentId, StatutDemandeAcces.Refusee, Now, Now);
        var lostRequest = await SeedRequestAsync(lost, agentId, StatutDemandeAcces.Refusee, Now, Now);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Documents.SingleAsync(d => d.Id == lost)).VisibleParTous = false; // restricted to nobody
        await db.SaveChangesAsync();

        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
        await notifications.NotifierDecisionAsync(visibleRequest);
        await notifications.NotifierDecisionAsync(lostRequest);

        var visibleReference = (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == stillVisible)).Reference;
        var lostReference = (await db.Documents.AsNoTracking().SingleAsync(d => d.Id == lost)).Reference;
        var sent = await db.Notifications.AsNoTracking().Where(n => n.DestinataireId == agentId).ToListAsync();

        Assert.Contains(sent, n => n.DocumentId == stillVisible && (n.Titre + n.Message).Contains(visibleReference));
        var forLost = Assert.Single(sent, n => n.DocumentId == lost);
        Assert.DoesNotContain(lostReference, forLost.Titre + forLost.Message);

        // The queued e-mail carries the same text.
        var mails = await db.CourrielsSortants.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(mails, m => (m.Sujet + m.Corps).Contains(lostReference));
    }
}
