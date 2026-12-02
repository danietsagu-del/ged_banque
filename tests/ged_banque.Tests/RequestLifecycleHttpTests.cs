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

/// <summary>Plan item 1.9: decisions on access requests (guards, concurrency, dates, automatic closing, purge, legacy repair).</summary>
public sealed class RequestLifecycleHttpTests
{
    private static int _number = 100;

    private sealed record Env(IsolatedHost Host, HttpClient Admin, Guid AdminEmploye, Guid RequesterEmploye, string RequesterUserId, Guid DocumentId, Guid RequestId);

    private static async Task<T> Db<T>(IsolatedHost host, Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static async Task<HttpClient> SignIn(IsolatedHost host, string email)
    {
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<Env> SetUp(IsolatedHost host, StatutDemandeAcces status = StatutDemandeAcces.EnAttente, bool archived = true)
    {
        var adminEmail = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        var adminId = await GedFixture.CreateUserAsync(host.Services, adminEmail, RoleNames.AdministrateurIT);
        var reqId = await GedFixture.CreateUserAsync(host.Services, $"req-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AgentBancaire, "JUR");
        var logical = $"archive/doc{Guid.NewGuid():N}/f.pdf";
        var physical = Path.Combine(host.Root, logical.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        await File.WriteAllTextAsync(physical, "pdf");

        var (adminEmp, reqEmp, docId, requestId) = await Db(host, async db =>
        {
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            var admin = await db.Employes.SingleAsync(e => e.UtilisateurId == adminId);
            var requester = await db.Employes.SingleAsync(e => e.UtilisateurId == reqId);
            var document = new Document
            {
                Reference = "RL-" + Guid.NewGuid().ToString("N")[..6], Titre = "t", DatePublication = DateTime.Now, EmployeId = admin.Id,
                DirectionId = (await db.Directions.FirstAsync(d => d.Code == "AUD")).Id,
                CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id)).Id, TypeDocumentId = type.Id,
                Statut = archived ? StatutDocument.Archive : StatutDocument.EnCours, DateArchivage = archived ? DateTime.Now : null
            };
            document.Versions.Add(new VersionDocument { NumeroVersion = 1, DateDebutValidite = DateTime.Now, CheminFichier = logical, EstActive = true });
            var request = new DemandeAccesDocument
            {
                Document = document, DemandeurId = requester.Id, DateDemande = DateTime.Now, Motif = "m", Numero = Interlocked.Increment(ref _number), Statut = status
            };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            return (admin.Id, requester.Id, document.Id, request.Id);
        });

        return new Env(host, await SignIn(host, adminEmail), adminEmp, reqEmp, reqId, docId, requestId);
    }

    private static async Task<HttpResponseMessage> Act(HttpClient client, string controller, string action, Guid id)
    {
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync($"/{controller}/{action}/{id}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
    }

    private static Task<DemandeAccesDocument> Request(IsolatedHost host, Guid id) =>
        Db(host, db => db.DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == id));

    [Fact]
    public async Task Acceptance_sets_the_dates_at_the_decision_and_a_second_decision_is_refused()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var e = await SetUp(host);

        await Act(e.Admin, "DemandesAcces", "Accepter", e.RequestId);
        var accepted = await Request(host, e.RequestId);
        Assert.Equal(StatutDemandeAcces.Acceptee, accepted.Statut);
        Assert.Equal(accepted.DateTraitement, accepted.DateMiseADisposition);
        Assert.Equal(TimeSpan.FromHours(24), accepted.DateExpirationAcces - accepted.DateMiseADisposition);

        await Act(e.Admin, "DemandesAcces", "Refuser", e.RequestId); // already decided
        Assert.Equal(StatutDemandeAcces.Acceptee, (await Request(host, e.RequestId)).Statut);
    }

    [Fact]
    public async Task Two_administrators_accepting_at_once_produce_one_decision_and_one_notification()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var e = await SetUp(host);
        var otherEmail = $"adm2-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, otherEmail, RoleNames.AdministrateurIT);
        var other = await SignIn(host, otherEmail);

        await Task.WhenAll(Act(e.Admin, "DemandesAcces", "Accepter", e.RequestId), Act(other, "DemandesAcces", "Accepter", e.RequestId));

        Assert.Equal(1, await Db(host, db => db.Notifications.CountAsync(n => n.DestinataireId == e.RequesterEmploye && n.Type == TypeNotification.DemandeAccesAcceptee)));
    }

    [Fact]
    public async Task Nobody_decides_their_own_request()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var e = await SetUp(host);
        await Db(host, async db => { (await db.DemandesAcces.SingleAsync(d => d.Id == e.RequestId)).DemandeurId = e.AdminEmploye; await db.SaveChangesAsync(); return 0; });

        await Act(e.Admin, "DemandesAcces", "Accepter", e.RequestId);

        Assert.Equal(StatutDemandeAcces.EnAttente, (await Request(host, e.RequestId)).Statut);
    }

    [Fact]
    public async Task A_request_cannot_be_accepted_when_the_requester_is_disabled_and_the_screen_says_why()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var e = await SetUp(host);
        await Db(host, async db => { (await db.Users.SingleAsync(u => u.Id == e.RequesterUserId)).EstActif = false; await db.SaveChangesAsync(); return 0; });

        await Act(e.Admin, "DemandesAcces", "Accepter", e.RequestId);
        Assert.Equal(StatutDemandeAcces.EnAttente, (await Request(host, e.RequestId)).Statut);

        var screen = WebUtility.HtmlDecode(await (await e.Admin.GetAsync("/DemandesAcces")).Content.ReadAsStringAsync());
        Assert.Contains("Le compte du demandeur est désactivé.", screen);

        await Act(e.Admin, "DemandesAcces", "Refuser", e.RequestId); // refusing stays possible
        Assert.Equal(StatutDemandeAcces.Refusee, (await Request(host, e.RequestId)).Statut);
    }

    [Fact]
    public async Task Blocking_and_reactivating_a_document_close_its_requests()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var blocked = await SetUp(host);
        await Act(blocked.Admin, "Documents", "Bloquer", blocked.DocumentId);
        Assert.Equal(StatutDemandeAcces.Refusee, (await Request(host, blocked.RequestId)).Statut);

        var reactivated = await SetUp(host, StatutDemandeAcces.Acceptee);
        await Act(reactivated.Admin, "Documents", "Desarchiver", reactivated.DocumentId);
        Assert.Equal(StatutDemandeAcces.Revoquee, (await Request(host, reactivated.RequestId)).Statut);
    }

    [Fact]
    public async Task The_purge_removes_the_copy_of_a_revoked_request_then_clears_its_path()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var e = await SetUp(host, StatutDemandeAcces.Revoquee);
        var logical = $"temporaire/Demande_{_number}/f.pdf";
        var physical = Path.Combine(host.Root, "temporaire", $"Demande_{_number}", "f.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        await File.WriteAllTextAsync(physical, "copy");
        await Db(host, async db => { (await db.DemandesAcces.SingleAsync(d => d.Id == e.RequestId)).CheminFichierTemporaire = logical; await db.SaveChangesAsync(); return 0; });

        using (var scope = host.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IRecuperationArchiveService>().PurgerCopiesExpireesAsync();

        Assert.False(File.Exists(physical));
        Assert.Null((await Request(host, e.RequestId)).CheminFichierTemporaire);
    }

    [Fact]
    public async Task A_failed_extraction_can_be_retried_with_fresh_dates()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var e = await SetUp(host, StatutDemandeAcces.Acceptee);
        var now = host.Factory.Clock.GetLocalNow().DateTime; // the application's clock, never the machine's time zone
        await Db(host, async db =>
        {
            var r = await db.DemandesAcces.SingleAsync(d => d.Id == e.RequestId);
            r.DateMiseADisposition = now.AddHours(-20); r.DateExpirationAcces = now.AddHours(4); r.CheminFichierTemporaire = null;
            await db.SaveChangesAsync();
            return 0;
        });

        await Act(e.Admin, "DemandesAcces", "RetryExtraction", e.RequestId);

        var after = await Request(host, e.RequestId);
        Assert.NotNull(after.CheminFichierTemporaire);
        Assert.True(after.DateExpirationAcces > now.AddHours(20)); // the window starts again
    }
}
