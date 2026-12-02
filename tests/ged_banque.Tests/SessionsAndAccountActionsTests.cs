using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.3: sessions (disabled accounts, ceiling, logout) and the account actions with their rules.</summary>
public sealed class SessionsAndAccountActionsTests
{
    private const string Password = GedFixture.TestPassword;

    private static async Task<(string Email, string UserId, Guid EmployeId)> UserAsync(IsolatedHost host, string role, string direction = "AUD")
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var id = await GedFixture.CreateUserAsync(host.Services, email, role, direction);
        using var scope = host.Services.CreateScope();
        var employe = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.UtilisateurId == id).Select(e => e.Id).SingleAsync();
        return (email, id, employe);
    }

    private static async Task<HttpClient> SignInAsync(IsolatedHost host, string email)
    {
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, Password)).StatusCode);
        return client;
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        var html = await (await client.GetAsync("/Documents/MesDemandes")).Content.ReadAsStringAsync();
        // MesDemandes has no form: take the token from the account list page, or the change-password page.
        var page = await client.GetAsync("/Account/ChangePassword");
        html = await page.Content.ReadAsStringAsync();
        return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> ActAsync(HttpClient client, string action, Guid employeId)
    {
        var token = await TokenAsync(client);
        return await client.PostAsync($"/User/{action}?employeId={employeId}", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["__RequestVerificationToken"] = token }));
    }

    private static async Task<T> Db<T>(IsolatedHost host, Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static bool IsLoginRedirect(HttpResponseMessage r) =>
        r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.Contains("/Account/Login");

    [Fact]
    public async Task A_disabled_account_loses_its_session_after_the_validation_interval()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = await SignInAsync(host, agent.Email);
        Assert.False(IsLoginRedirect(await client.GetAsync("/Documents")));

        await Db(host, async db => { (await db.Users.SingleAsync(u => u.Id == agent.UserId)).EstActif = false; await db.SaveChangesAsync(); return 0; });
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(2));

        Assert.True(IsLoginRedirect(await client.GetAsync("/Documents")));
    }

    [Fact]
    public async Task The_absolute_ceiling_of_ten_hours_holds_even_with_a_busy_session()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = await SignInAsync(host, agent.Email);

        for (var i = 0; i < 24; i++) // activity every 25 minutes keeps the 30-minute sliding window alive for 10 hours
        {
            host.Factory.Clock.Advance(TimeSpan.FromMinutes(25));
            Assert.False(IsLoginRedirect(await client.GetAsync("/Documents")), $"still signed in after {(i + 1) * 25} minutes");
        }

        host.Factory.Clock.Advance(TimeSpan.FromMinutes(25)); // 10 h 25 min after sign-in: past the ceiling
        Assert.True(IsLoginRedirect(await client.GetAsync("/Documents")));
    }

    [Fact]
    public async Task Changing_ones_own_password_keeps_that_session_but_never_restarts_the_ten_hour_ceiling()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = await SignInAsync(host, agent.Email);
        var other = await SignInAsync(host, agent.Email);

        for (var i = 0; i < 21; i++) // 8 h 45 min of activity
        {
            host.Factory.Clock.Advance(TimeSpan.FromMinutes(25));
            Assert.False(IsLoginRedirect(await client.GetAsync("/Documents")));
        }

        var token = await TokenAsync(client);
        const string Changed = "Chang3d#Password77";
        var change = await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["__RequestVerificationToken"] = token, ["MotDePasseActuel"] = Password, ["NouveauMotDePasse"] = Changed, ["ConfirmationMotDePasse"] = Changed }));
        Assert.Equal(HttpStatusCode.Redirect, change.StatusCode);

        // The session that changed the password stays valid (its stamp was refreshed); the account's other sessions fall.
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.False(IsLoginRedirect(await client.GetAsync("/Documents")));
        Assert.True(IsLoginRedirect(await other.GetAsync("/Documents")));

        // The refresh did not give it a new ten hours: the ceiling is counted from the original sign-in.
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(25));  // 9 h 12 min after the sign-in
        Assert.False(IsLoginRedirect(await client.GetAsync("/Documents")));
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(25));  // 9 h 37 min
        Assert.False(IsLoginRedirect(await client.GetAsync("/Documents")));
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(25));  // 10 h 02 min: past the ceiling
        Assert.True(IsLoginRedirect(await client.GetAsync("/Documents")));
    }

    [Fact]
    public async Task Signing_out_drops_every_other_session_of_the_account_and_pages_are_not_cached()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var first = await SignInAsync(host, agent.Email);
        var second = await SignInAsync(host, agent.Email);

        var page = await first.GetAsync("/Documents");
        Assert.Contains("no-store", page.Headers.CacheControl?.ToString());

        var token = await TokenAsync(first);
        var logout = await first.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Contains("cache", logout.Headers.GetValues("Clear-Site-Data").Single());

        host.Factory.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(IsLoginRedirect(await second.GetAsync("/Documents")));
    }

    [Fact]
    public async Task Deactivating_an_account_closes_its_requests_and_reactivating_restores_nothing()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var requestId = await Db(host, async db =>
        {
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            var doc = new Document
            {
                Reference = "DA-1", Titre = "t", DatePublication = DateTime.Now, EmployeId = agent.EmployeId,
                DirectionId = (await db.Directions.FirstAsync(d => d.Code == "AUD")).Id,
                CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id)).Id, TypeDocumentId = type.Id,
                Statut = StatutDocument.Archive
            };
            var request = new DemandeAccesDocument { Document = doc, DemandeurId = agent.EmployeId, DateDemande = DateTime.Now, Motif = "m", Numero = 1 };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            return request.Id;
        });
        var client = await SignInAsync(host, admin.Email);

        await ActAsync(client, "Deactivate", agent.EmployeId);
        Assert.False((await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == agent.UserId))).EstActif);
        Assert.Equal(StatutDemandeAcces.Refusee, (await Db(host, db => db.DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == requestId))).Statut);

        // A failed-attempts counter and a lockout left over from before the deactivation must not survive the reactivation.
        await Db(host, db => db.Users.Where(u => u.Id == agent.UserId).ExecuteUpdateAsync(x => x.SetProperty(u => u.AccessFailedCount, 4).SetProperty(u => u.LockoutEnd, DateTimeOffset.UtcNow.AddHours(1))));

        await ActAsync(client, "Reactivate", agent.EmployeId);
        var reactivated = await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == agent.UserId));
        Assert.True(reactivated.EstActif);
        Assert.Equal(0, reactivated.AccessFailedCount);
        Assert.Null(reactivated.LockoutEnd);
        Assert.Equal(StatutDemandeAcces.Refusee, (await Db(host, db => db.DemandesAcces.AsNoTracking().SingleAsync(d => d.Id == requestId))).Statut);
    }

    [Fact]
    public async Task Two_administrators_deactivating_each_other_at_once_leave_one_usable()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Seed:AdminEmail"] = "seed@africagoldenbank.com" });
        _ = host.Factory.Server;
        var a = await UserAsync(host, RoleNames.AdministrateurIT);
        var b = await UserAsync(host, RoleNames.AdministrateurIT);
        // The seed administrator has no password: not usable, so exactly A and B count.
        var clientA = await SignInAsync(host, a.Email);
        var clientB = await SignInAsync(host, b.Email);

        await Task.WhenAll(ActAsync(clientA, "Deactivate", b.EmployeId), ActAsync(clientB, "Deactivate", a.EmployeId));

        var active = await Db(host, db => db.Users.AsNoTracking().Where(u => (u.Id == a.UserId || u.Id == b.UserId) && u.EstActif).CountAsync());
        Assert.Equal(1, active);
    }

    [Fact]
    public async Task An_editor_unlocks_and_deactivates_nobody_but_an_administrator_unlocks()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var editor = await UserAsync(host, RoleNames.Editeur, "AUD");
        var ownAgent = await UserAsync(host, RoleNames.AgentBancaire, "AUD");
        var otherAgent = await UserAsync(host, RoleNames.AgentBancaire, "JUR");
        var otherEditor = await UserAsync(host, RoleNames.Editeur, "AUD");
        await Db(host, async db =>
        {
            foreach (var id in new[] { ownAgent.UserId, otherAgent.UserId, otherEditor.UserId })
                (await db.Users.SingleAsync(u => u.Id == id)).LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
            await db.SaveChangesAsync();
            return 0;
        });
        var client = await SignInAsync(host, editor.Email);

        await ActAsync(client, "Unlock", ownAgent.EmployeId);
        await ActAsync(client, "Unlock", otherAgent.EmployeId);
        await ActAsync(client, "Unlock", otherEditor.EmployeId);
        await ActAsync(client, "Deactivate", ownAgent.EmployeId);

        // Accounts are managed by administrators only: not even an agent of the editor's own direction.
        async Task<ApplicationUser> Load(string id) => await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == id));
        Assert.NotNull((await Load(ownAgent.UserId)).LockoutEnd);
        Assert.NotNull((await Load(otherAgent.UserId)).LockoutEnd);
        Assert.NotNull((await Load(otherEditor.UserId)).LockoutEnd);
        Assert.True((await Load(ownAgent.UserId)).EstActif);

        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        await ActAsync(await SignInAsync(host, admin.Email), "Unlock", ownAgent.EmployeId);
        Assert.Null((await Load(ownAgent.UserId)).LockoutEnd);
    }

    [Fact]
    public async Task With_email_off_the_link_is_shown_once_to_an_admin_never_to_an_editor_and_a_recent_email_change_blocks_an_admin_link()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var editor = await UserAsync(host, RoleNames.Editeur);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var otherAdmin = await UserAsync(host, RoleNames.AdministrateurIT);

        var asEditor = await SignInAsync(host, editor.Email);
        var refused = await ActAsync(asEditor, "SendSetupLink", agent.EmployeId);
        var refusedPage = WebUtility.HtmlDecode(await (await asEditor.GetAsync(refused.Headers.Location)).Content.ReadAsStringAsync());
        Assert.DoesNotContain("/Account/SetPassword?userId=", refusedPage);

        var asAdmin = await SignInAsync(host, admin.Email);
        var shown = await ActAsync(asAdmin, "SendSetupLink", agent.EmployeId);
        var firstView = WebUtility.HtmlDecode(await (await asAdmin.GetAsync(shown.Headers.Location)).Content.ReadAsStringAsync());
        Assert.Contains("/Account/SetPassword?userId=", firstView);
        var secondView = await (await asAdmin.GetAsync("/User")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("/Account/SetPassword?userId=", WebUtility.HtmlDecode(secondView)); // shown once

        await Db(host, async db => { (await db.Users.SingleAsync(u => u.Id == otherAdmin.UserId)).EmailChangedAt = DateTime.Now; await db.SaveChangesAsync(); return 0; });
        var blocked = await ActAsync(asAdmin, "SendSetupLink", otherAdmin.EmployeId);
        var blockedPage = WebUtility.HtmlDecode(await (await asAdmin.GetAsync(blocked.Headers.Location)).Content.ReadAsStringAsync());
        Assert.DoesNotContain("/Account/SetPassword?userId=", blockedPage);
        Assert.Contains("moins de 24 heures", blockedPage);
    }

    [Fact]
    public async Task A_resent_link_empties_the_previous_email_body()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Email:Actif"] = "true", ["Email:Hote"] = "127.0.0.1", ["Email:Port"] = "1" });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = await SignInAsync(host, admin.Email);

        await ActAsync(client, "SendSetupLink", agent.EmployeId);
        await ActAsync(client, "SendSetupLink", agent.EmployeId);

        var mails = await Db(host, db => db.CourrielsSortants.AsNoTracking().Where(c => c.Destinataire == agent.Email).OrderBy(c => c.DateCreation).ToListAsync());
        Assert.Equal(2, mails.Count);
        Assert.Contains(mails, m => m.Corps.Contains("/Account/SetPassword?userId="));
        Assert.Equal(1, mails.Count(m => m.Corps == string.Empty));
    }
}
