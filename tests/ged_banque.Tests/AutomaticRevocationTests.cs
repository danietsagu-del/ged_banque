using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>An accepted access request is revoked by itself once its access period is over; the page of the requester stays short and spaced.</summary>
public sealed class AutomaticRevocationTests
{
    private static async Task<(Guid Expired, Guid Running, Guid AgentId, string AgentEmail)> SeedAsync(IsolatedHost host)
    {
        var doc = await PublishedDocuments.CreateAsync(host, "Archivée");
        var other = await PublishedDocuments.CreateAsync(host, "Autre");
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, "JUR");
        await using var db = host.NewContext();
        var agentId = (await db.Employes.AsNoTracking().SingleAsync(e => e.UtilisateurId == userId)).Id;
        var now = host.Factory.Clock.GetLocalNow().DateTime;

        DemandeAccesDocument Request(Guid document, int number, DateTime expires) => new()
        {
            DocumentId = document, DemandeurId = agentId, DateDemande = now.AddDays(-2), Motif = "besoin", Numero = number,
            Statut = StatutDemandeAcces.Acceptee, DateTraitement = now.AddDays(-1), DateMiseADisposition = now.AddDays(-1), DateExpirationAcces = expires
        };
        var expired = Request(doc.DocumentId, 1, now.AddMinutes(-5));
        var running = Request(other.DocumentId, 2, now.AddHours(3));
        db.DemandesAcces.AddRange(expired, running);
        await db.SaveChangesAsync();
        return (expired.Id, running.Id, agentId, email);
    }

    [Fact]
    public async Task An_accepted_request_whose_period_is_over_is_revoked_and_the_requester_is_told_while_a_running_one_is_left_alone()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (expired, running, agentId, _) = await SeedAsync(host);

        using (var scope = host.Services.CreateScope())
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IAccessRequestLifecycle>().RevokeExpiredAsync());

        await using var db = host.NewContext();
        var revoked = await db.DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == expired);
        Assert.Equal(StatutDemandeAcces.Revoquee, revoked.Statut);
        Assert.Contains("révocation automatique", revoked.MotifDecision);
        Assert.Equal(StatutDemandeAcces.Acceptee, (await db.DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == running)).Statut);

        Assert.Contains(await db.Notifications.AsNoTracking().ToListAsync(),
            n => n.DestinataireId == agentId && n.Type == TypeNotification.AccessExpired && n.DemandeAccesId == expired);
        Assert.Empty(await db.CourrielsSortants.AsNoTracking().ToListAsync()); // in the application only: no e-mail for an expiry
        Assert.Contains(await db.AuditLogs.AsNoTracking().ToListAsync(), a => a.TypeAction == TypeActionAudit.RequestAutoClosed);

        // Idempotent: a second pass finds nothing left to revoke.
        using var again = host.Services.CreateScope();
        Assert.Equal(0, await again.ServiceProvider.GetRequiredService<IAccessRequestLifecycle>().RevokeExpiredAsync());
    }

    [Fact]
    public async Task The_period_ending_while_the_site_is_stopped_is_caught_up_by_the_next_pass()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (expired, running, _, _) = await SeedAsync(host);

        host.Factory.Clock.Advance(TimeSpan.FromHours(24)); // both periods are over by the next pass
        using var scope = host.Services.CreateScope();
        Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<IAccessRequestLifecycle>().RevokeExpiredAsync());

        await using var db = host.NewContext();
        Assert.All(await db.DemandesAcces.AsNoTracking().Where(d => d.Id == expired || d.Id == running).ToListAsync(),
            d => Assert.Equal(StatutDemandeAcces.Revoquee, d.Statut));
    }

    [Fact]
    public async Task The_requester_page_is_laid_out_in_a_card_and_says_only_when_the_access_expires_or_expired()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (_, _, _, email) = await SeedAsync(host);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        var page = WebUtility.HtmlDecode(await (await client.GetAsync("/Documents/MesDemandes")).Content.ReadAsStringAsync());

        Assert.Contains("ged-requests", page);                 // the spaced card
        Assert.DoesNotContain("table-sm", page);               // the cramped table is gone
        Assert.Contains("Expiré le ", page);                   // the expired access: just the date
        Assert.DoesNotContain("La copie temporaire a été supprimée", page);
        Assert.DoesNotContain("Soumettez une nouvelle demande", page);
        Assert.Contains("Expire le ", page);                   // the running one: its end
    }
}
