using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The lockout of repeated wrong passwords: it doubles at each repeat (15 min, 30 min, 1 h...) for the password step too, a successful
/// sign-in ends the series, and a wrong current password on the change page counts like a wrong password at sign-in.
/// </summary>
public sealed class PasswordLockoutTests
{
    private const string Password = GedFixture.TestPassword;

    private static async Task<(string Email, string UserId)> UserAsync(IsolatedHost host, string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        return (email, await GedFixture.CreateUserAsync(host.Services, email, role));
    }

    private static async Task<T> InDbAsync<T>(IsolatedHost host, Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static Task<(int Count, int Failed, DateTimeOffset? End)> StateAsync(IsolatedHost host, string userId) =>
        InDbAsync(host, async db =>
        {
            var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == userId);
            return (u.LockoutCount, u.AccessFailedCount, u.LockoutEnd);
        });

    private static Task UnlockAsync(IsolatedHost host, string userId) =>
        InDbAsync(host, db => db.Users.Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null).SetProperty(u => u.AccessFailedCount, 0)));

    private static async Task<HttpResponseMessage> ChangePasswordAsync(HttpClient client, string current, string next)
    {
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["MotDePasseActuel"] = current, ["NouveauMotDePasse"] = next, ["ConfirmationMotDePasse"] = next,
            ["__RequestVerificationToken"] = token
        }));
    }

    [Fact]
    public async Task A_repeated_password_lockout_lasts_twice_as_long_and_a_successful_sign_in_ends_the_series()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);

        async Task<(int Count, TimeSpan Remaining)> LockAsync()
        {
            for (var i = 0; i < 5; i++)
                await GedFixture.LoginAsync(host.Factory.CreateAppClient(), agent.Email, "Wrong#Pass1");
            var state = await StateAsync(host, agent.UserId);
            return (state.Count, state.End!.Value - DateTimeOffset.UtcNow);
        }

        var first = await LockAsync();
        Assert.Equal(1, first.Count);
        Assert.InRange(first.Remaining.TotalMinutes, 13, 16);
        // Locked: even the right password is refused.
        Assert.NotEqual(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), agent.Email, Password)).StatusCode);

        await UnlockAsync(host, agent.UserId);
        var second = await LockAsync();
        Assert.Equal(2, second.Count);
        Assert.InRange(second.Remaining.TotalMinutes, 28, 31); // twice as long

        await UnlockAsync(host, agent.UserId);
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), agent.Email, Password)).StatusCode);
        Assert.Equal(0, (await StateAsync(host, agent.UserId)).Count); // the series is over
    }

    [Fact]
    public async Task Five_wrong_current_passwords_on_the_change_page_lock_the_account_and_end_the_session()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, agent.Email, Password)).StatusCode);

        // The first four are answered with the form again; the fifth locks the account and sends the person back to the sign-in.
        for (var i = 0; i < 4; i++)
            Assert.Equal(HttpStatusCode.OK, (await ChangePasswordAsync(client, "Wrong#Pass1", "Nouveau#Secret2026")).StatusCode);
        var fifth = await ChangePasswordAsync(client, "Wrong#Pass1", "Nouveau#Secret2026");
        Assert.Equal(HttpStatusCode.Redirect, fifth.StatusCode);
        Assert.Contains("/Account/Login", fifth.Headers.Location!.OriginalString);

        var state = await StateAsync(host, agent.UserId);
        Assert.Equal(1, state.Count);
        Assert.InRange((state.End!.Value - DateTimeOffset.UtcNow).TotalMinutes, 13, 16);
        Assert.NotEqual(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), agent.Email, Password)).StatusCode);
        Assert.True(await InDbAsync(host, db => db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.ConnexionEchouee
                                                                         && a.Details.Contains("changement de mot de passe"))));
    }

    [Fact]
    public async Task A_successful_change_clears_the_failures_counted_before_it()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, agent.Email, Password)).StatusCode);

        for (var i = 0; i < 3; i++) await ChangePasswordAsync(client, "Wrong#Pass1", "Nouveau#Secret2026");
        Assert.Equal(3, (await StateAsync(host, agent.UserId)).Failed);

        Assert.Equal(HttpStatusCode.Redirect, (await ChangePasswordAsync(client, Password, "Nouveau#Secret2026")).StatusCode);

        Assert.Equal(0, (await StateAsync(host, agent.UserId)).Failed);
    }

    [Fact]
    public async Task For_an_administrator_the_change_page_counts_in_the_administrator_limiter_and_never_locks_the_account()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, admin.Email, Password)).StatusCode);

        for (var i = 0; i < 5; i++) await ChangePasswordAsync(client, "Wrong#Pass1", "Nouveau#Secret2026");

        // Blocked for this address: even the right current password is refused, with the reason, and nothing changed.
        var refused = await ChangePasswordAsync(client, Password, "Nouveau#Secret2026");
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("Trop d'échecs", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()));
        Assert.Null((await StateAsync(host, admin.UserId)).End); // the account itself is never locked (a stranger cannot lock the administrator out)
    }
}
