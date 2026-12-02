using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The default password of the first user load is shared by everybody: it stops opening the account after a delay, it never opens
/// it again once the person has chosen their own password or received a link, and it can never be chosen again.
/// </summary>
public sealed class InitialPasswordTests
{
    private const string DefaultPassword = "Defaut#Banque2026";
    private const string Chosen = "Mon#Secret2026x";

    /// <summary>An isolated host (own clock) with an account loaded the way scripts/load-users.sql loads it, valid 7 days.</summary>
    private static async Task<(IsolatedHost Host, string Email, string UserId)> LoadedAccountAsync()
    {
        var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"loaded-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, "AUD", DefaultPassword);

        await using var db = host.NewContext();
        var user = await db.Users.SingleAsync(u => u.Id == userId);
        user.MustChangePassword = true;
        user.InitialPasswordHash = user.PasswordHash;
        user.InitialPasswordExpiresAt = host.Factory.Clock.GetLocalNow().DateTime.AddDays(7);
        await db.SaveChangesAsync();
        return (host, email, userId);
    }

    private static async Task<bool> SignsInAsync(IsolatedHost host, string email, string password) =>
        (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), email, password)).StatusCode == HttpStatusCode.Redirect;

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
    public async Task The_default_password_opens_the_account_on_day_6_and_no_longer_on_day_8()
    {
        var (host, email, _) = await LoadedAccountAsync();
        await using var _ = host;

        host.Factory.Clock.Advance(TimeSpan.FromDays(6));
        Assert.True(await SignsInAsync(host, email, DefaultPassword));

        host.Factory.Clock.Advance(TimeSpan.FromDays(2));
        Assert.False(await SignsInAsync(host, email, DefaultPassword));

        // Refused like any wrong password (no hint to the caller), but the audit says why.
        await using var db = host.NewContext();
        Assert.True(await db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.ConnexionEchouee
                                                     && a.Details.Contains("Mot de passe initial expiré")));
    }

    [Fact]
    public async Task A_link_gives_an_expired_account_back_and_the_default_password_cannot_be_chosen_again()
    {
        var (host, email, userId) = await LoadedAccountAsync();
        await using var _ = host;
        host.Factory.Clock.Advance(TimeSpan.FromDays(8));
        Assert.False(await SignsInAsync(host, email, DefaultPassword));

        using var scope = host.Services.CreateScope();
        var links = scope.ServiceProvider.GetRequiredService<IPasswordSetupLinkService>();
        var user = (await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByIdAsync(userId))!;
        var link = await links.IssueAsync(user, SetupLinkChannel.Screen);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(link.Url).Query);

        // The default password is refused as a new password, the link stays usable.
        var reuse = await links.CompleteAsync(query["userId"]!, query["token"]!, DefaultPassword);
        Assert.Equal(SetupOutcome.PasswordRejected, reuse.Outcome);
        Assert.Contains(reuse.Errors, e => e.Code == InitialPasswordValidator.ErrorCode);

        var done = await links.CompleteAsync(query["userId"]!, query["token"]!, Chosen);
        Assert.Equal(SetupOutcome.Succeeded, done.Outcome);

        await using var db = host.NewContext();
        Assert.Null((await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).InitialPasswordExpiresAt);
        Assert.True(await SignsInAsync(host, email, Chosen));
        Assert.False(await SignsInAsync(host, email, DefaultPassword));
    }

    [Fact]
    public async Task Choosing_a_password_ends_the_delay_and_going_back_to_the_default_one_is_refused()
    {
        var (host, email, userId) = await LoadedAccountAsync();
        await using var _ = host;
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, DefaultPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await ChangePasswordAsync(client, DefaultPassword, Chosen)).StatusCode);
        await using (var db = host.NewContext())
        {
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            Assert.Null(user.InitialPasswordExpiresAt);
            Assert.False(user.MustChangePassword);
        }

        // Well past the 7 days: the account still opens with the chosen password.
        host.Factory.Clock.Advance(TimeSpan.FromDays(30));
        Assert.True(await SignsInAsync(host, email, Chosen));

        // A new session (the first one ended with the 30 days).
        var again = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(again, email, Chosen)).StatusCode);
        var back = await ChangePasswordAsync(again, Chosen, DefaultPassword);
        Assert.Equal(HttpStatusCode.OK, back.StatusCode); // the form again, with the reason
        Assert.Contains("mot de passe initial", WebUtility.HtmlDecode(await back.Content.ReadAsStringAsync()));
        Assert.True(await SignsInAsync(host, email, Chosen));
    }

    [Fact]
    public async Task An_ordinary_account_is_not_affected_by_the_delay()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"ordinary-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, "AUD", DefaultPassword);

        host.Factory.Clock.Advance(TimeSpan.FromDays(60));

        Assert.True(await SignsInAsync(host, email, DefaultPassword));
    }
}
