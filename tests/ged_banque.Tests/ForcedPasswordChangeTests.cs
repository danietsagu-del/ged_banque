using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.2: a user who must change their password reaches nothing else; the change page enforces the rules.</summary>
[Collection(GedCollection.Name)]
public sealed class ForcedPasswordChangeTests(GedFixture fixture) : IAsyncLifetime
{
    private const string NewPassword = "Brand#New9pass";

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task SetMustChangeAsync(string userId, bool value)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Users.SingleAsync(u => u.Id == userId)).MustChangePassword = value;
        await db.SaveChangesAsync();
    }

    private async Task<(HttpClient Client, string UserId, string Email)> SignInAsync(string role, bool mustChange)
    {
        var email = $"force-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, role);
        if (mustChange) await SetMustChangeAsync(userId, true);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return (client, userId, email);
    }

    private static async Task<HttpResponseMessage> PostChangeAsync(HttpClient client, string current, string next, string? confirm = null)
    {
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["MotDePasseActuel"] = current, ["NouveauMotDePasse"] = next, ["ConfirmationMotDePasse"] = confirm ?? next,
            ["__RequestVerificationToken"] = token
        }));
    }

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

    [Theory]
    [InlineData(RoleNames.AgentBancaire)]
    [InlineData(RoleNames.Editeur)]
    [InlineData(RoleNames.AdministrateurIT)]
    public async Task Every_page_but_the_allowed_ones_redirects_to_the_change_page(string role)
    {
        var (client, _, _) = await SignInAsync(role, mustChange: true);

        var urls = new List<string> { "/Documents", "/espace/notes-de-service", "/Notifications", "/Documents/MesDemandes" };
        if (role == RoleNames.AdministrateurIT) urls.AddRange(["/User", "/Supervision", "/Direction"]);

        foreach (var url in urls)
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location!.OriginalString == "/Account/ChangePassword",
                $"{url} -> {(int)response.StatusCode} {response.Headers.Location}");
        }

        // The allowed pages stay reachable.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/ChangePassword")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/AccessDenied")).StatusCode);
    }

    [Fact]
    public async Task A_scripted_call_gets_403_instead_of_a_redirect()
    {
        var (client, _, _) = await SignInAsync(RoleNames.AgentBancaire, mustChange: true);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/espace/notes-de-service");
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task The_requirement_is_read_from_the_database_not_from_the_cookie()
    {
        var (client, userId, _) = await SignInAsync(RoleNames.AgentBancaire, mustChange: false);
        Assert.NotEqual(HttpStatusCode.Redirect, (await client.GetAsync("/Documents")).StatusCode);

        await SetMustChangeAsync(userId, true); // the same session, no new sign-in
        var blocked = await client.GetAsync("/Documents");
        Assert.Equal("/Account/ChangePassword", blocked.Headers.Location?.OriginalString);

        await SetMustChangeAsync(userId, false);
        Assert.NotEqual(HttpStatusCode.Redirect, (await client.GetAsync("/Documents")).StatusCode);
    }

    [Fact]
    public async Task Signing_out_stays_possible_while_the_change_is_forced()
    {
        var (client, _, _) = await SignInAsync(RoleNames.AgentBancaire, mustChange: true);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        var logout = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        }));

        Assert.Equal(HttpStatusCode.Redirect, logout.StatusCode);
        Assert.Contains("/Account/Login", logout.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task A_valid_change_clears_the_requirement_keeps_the_session_and_is_audited()
    {
        var (client, userId, email) = await SignInAsync(RoleNames.AgentBancaire, mustChange: true);

        var response = await PostChangeAsync(client, GedFixture.TestPassword, NewPassword);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.NotEqual("/Account/ChangePassword", response.Headers.Location!.OriginalString);
        Assert.NotEqual(HttpStatusCode.Redirect, (await client.GetAsync("/Documents")).StatusCode); // still signed in, no longer blocked

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False((await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).MustChangePassword);
        Assert.True(await db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.PasswordChanged && a.Cible == email));

        // The old password is gone, the new one works.
        var fresh = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.OK, (await GedFixture.LoginAsync(fresh, email, GedFixture.TestPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(fresh, email, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task The_change_is_refused_for_a_wrong_current_password_the_same_password_the_leaked_one_and_a_weak_one()
    {
        var (client, userId, _) = await SignInAsync(RoleNames.AgentBancaire, mustChange: true);

        var wrong = await BodyAsync(await PostChangeAsync(client, "pas-le-bon", NewPassword));
        Assert.Contains("Le mot de passe actuel est incorrect.", wrong);

        var same = await BodyAsync(await PostChangeAsync(client, GedFixture.TestPassword, GedFixture.TestPassword));
        Assert.Contains("Le nouveau mot de passe doit être différent de l'actuel.", same);

        var leaked = await BodyAsync(await PostChangeAsync(client, GedFixture.TestPassword, LeakedCredentials.AdminPassword));
        Assert.Contains("a été divulgué", leaked);

        var weak = await BodyAsync(await PostChangeAsync(client, GedFixture.TestPassword, "abc"));
        Assert.Contains("trop court", weak);

        var mismatch = await BodyAsync(await PostChangeAsync(client, GedFixture.TestPassword, NewPassword, "autre"));
        Assert.Contains("La confirmation ne correspond pas", mismatch);

        // Nothing changed.
        using var scope = fixture.Services.CreateScope();
        Assert.True((await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == userId)).MustChangePassword);
    }
}
