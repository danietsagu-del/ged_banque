using System.Net;
using ged_banque.Controllers;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ged_banque.Tests.Infrastructure.AuthTestSupport;

namespace ged_banque.Tests;

/// <summary>
/// Account security: rate-limit keys per IPv6 /64, the lockout series reset by an administrator, the administrator network checked
/// on every request, no promotion right after a change of address, the second factor's network rule for administrators only,
/// no second factor handed out by a stolen session, and the shared default password that opens no session.
/// </summary>
public sealed class AccountSecurityTests
{
    private const string Inside = "10.20.0.5";
    private const string Outside = "203.0.113.7";

    // --- Rate-limit keys (IPv6 /64) ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2:bbbb:cccc:dddd:eeee", true)]   // one device's /64: one key
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1", false)]                       // two /64: two keys
    [InlineData("10.0.0.5", "::ffff:10.0.0.5", true)]                               // an IPv4 address and its transcription
    [InlineData("10.0.0.5", "10.0.0.6", false)]                                     // IPv4: never grouped
    public void Rate_limit_keys_group_an_ipv6_client_by_its_64_network_and_never_an_ipv4_one(string a, string b, bool same)
    {
        Assert.Equal(same, ClientAddress.RateLimitKey(IPAddress.Parse(a)) == ClientAddress.RateLimitKey(IPAddress.Parse(b)));
    }

    [Fact]
    public void The_exact_address_stays_the_one_written_in_the_audit()
    {
        var address = IPAddress.Parse("2001:db8:1:2:aaaa::1");

        Assert.Equal("2001:db8:1:2::/64", ClientAddress.RateLimitKey(address));
        Assert.Equal("2001:db8:1:2:aaaa::1", ClientAddress.Normalize(address));
        Assert.Equal("unknown", ClientAddress.RateLimitKey(null));
    }

    // --- Lockout series reset -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Unlocking_or_reactivating_an_account_ends_its_series_of_lockouts()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordLoginAsync(client, admin.Email)).StatusCode);

        await UpdateAsync(host, agent.UserId, u => { u.LockoutCount = 4; u.LockoutEnd = DateTimeOffset.UtcNow.AddHours(4); });
        await PostFormAsync(client, $"/User/Unlock?employeId={agent.EmployeId}", [], "/User");
        Assert.Equal(0, (await LoadAsync(host, agent.UserId)).LockoutCount);

        await UpdateAsync(host, agent.UserId, u => { u.LockoutCount = 3; u.EstActif = false; });
        await PostFormAsync(client, $"/User/Reactivate?employeId={agent.EmployeId}", [], "/User");
        var reactivated = await LoadAsync(host, agent.UserId);
        Assert.True(reactivated.EstActif);
        Assert.Equal(0, reactivated.LockoutCount);
    }

    // --- Administrator network on every request -----------------------------------------------------------------------

    [Fact]
    public async Task An_administrator_session_used_from_outside_the_allowed_networks_is_closed_everywhere_and_audited()
    {
        await using var host = await HostAsync(new()
        {
            ["Security:AdminNetworkRestriction"] = "Enforced", ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16"
        });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordLoginAsync(client, admin.Email, Inside)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/Direction", Inside)).StatusCode);
        var stampBefore = (await LoadAsync(host, admin.UserId)).SecurityStamp;

        // The same cookie from elsewhere (a stolen session).
        var stolen = await SendAsync(client, HttpMethod.Get, "/Direction", Outside);

        Assert.Equal(HttpStatusCode.Redirect, stolen.StatusCode);
        Assert.Equal("/Account/Login", stolen.Headers.Location?.OriginalString);
        Assert.NotEqual(stampBefore, (await LoadAsync(host, admin.UserId)).SecurityStamp); // every session of the account falls
        Assert.Equal(1, await host.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM AuditLogs WHERE Details LIKE N'Session administrateur refusée%' AND Details LIKE N'%{Outside}%'"));

        // A POST from outside is refused too, without a redirect.
        var other = host.Factory.CreateAppClient();
        await PasswordLoginAsync(other, admin.Email, Inside);
        var token = await TokenAsync(other, "/Direction/Create", Inside);
        var post = await SendAsync(other, HttpMethod.Post, "/Direction/Create", Outside,
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
    }

    [Fact]
    public async Task Other_roles_are_not_bound_to_the_administrator_networks()
    {
        await using var host = await HostAsync(new()
        {
            ["Security:AdminNetworkRestriction"] = "Enforced", ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16"
        });
        _ = host.Factory.Server;
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();
        await PasswordLoginAsync(client, agent.Email, Outside);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/Notifications", Outside)).StatusCode);
    }

    // --- No promotion right after a change of address -----------------------------------------------------------------

    [Theory]
    [InlineData(true, null, true)]     // the address changes in the same edit
    [InlineData(false, -2, true)]      // it changed 2 hours ago
    [InlineData(false, -25, false)]    // it changed more than 24 hours ago
    [InlineData(false, null, false)]   // it never changed
    public void A_promotion_waits_until_the_address_is_24_hours_old(bool changesNow, int? changedHoursAgo, bool refused)
    {
        var now = new DateTime(2026, 11, 20, 10, 0, 0);
        DateTime? changedAt = changedHoursAgo is { } hours ? now.AddHours(hours) : null;

        Assert.Equal(refused, AccountChangeRules.PromotionWaitsForTheAddress(true, "old@x.com", changesNow ? "new@x.com" : "OLD@x.com", changedAt, now));
        Assert.False(AccountChangeRules.PromotionWaitsForTheAddress(false, "old@x.com", "new@x.com", now, now)); // no promotion, no rule
    }

    [Fact]
    public async Task Changing_the_address_and_promoting_in_the_same_edit_is_refused()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();
        await PasswordLoginAsync(client, admin.Email);
        Guid direction;
        using (var scope = host.Services.CreateScope())
            direction = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.Id == agent.EmployeId).Select(e => e.DirectionId).SingleAsync();

        var newEmail = $"new-{Guid.NewGuid():N}@africagoldenbank.com";
        await PostFormAsync(client, "/User/Edit", new()
        {
            ["EmployeId"] = agent.EmployeId.ToString(), ["Nom"] = "Test", ["Prenom"] = "Agent", ["Email"] = newEmail,
            ["DirectionId"] = direction.ToString(), ["Role"] = RoleNames.AdministrateurIT
        }, $"/User/Edit?employeId={agent.EmployeId}");

        var after = await LoadAsync(host, agent.UserId);
        Assert.Equal(agent.Email, after.Email);
        Assert.Equal(0, await host.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE ur.UserId = '{agent.UserId}' AND r.Name = N'{RoleNames.AdministrateurIT}'"));
    }

    // --- Second factor --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_human_resources_account_with_a_second_factor_signs_in_from_outside_the_administrator_networks()
    {
        await using var host = await HostAsync(new()
        {
            ["Security:HumanResourcesMfaRequired"] = "true",
            ["Security:AdminNetworkRestriction"] = "Enforced", ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16"
        });
        _ = host.Factory.Server;
        var hr = await UserAsync(host, RoleNames.HumanResources);
        var setup = host.Factory.CreateAppClient();
        await PasswordLoginAsync(setup, hr.Email, Outside);
        Assert.Equal(10, (await EnrollAsync(host.Services, setup, hr.UserId, Outside)).Count);

        var client = host.Factory.CreateAppClient();
        var step = await PasswordLoginAsync(client, hr.Email, Outside);
        Assert.Contains("LoginMfa", step.Headers.Location!.OriginalString);
        var second = await PostFormAsync(client, "/Account/LoginMfa", new() { ["Code"] = Totp(await SharedKeyAsync(host.Services, hr.UserId)) }, "/Account/LoginMfa", Outside);

        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode); // signed in, not refused for the network
        Assert.DoesNotContain("LoginMfa", second.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Once_the_second_factor_is_on_a_session_alone_can_neither_see_its_key_nor_get_new_recovery_codes()
    {
        await using var host = await HostAsync(new() { ["Security:AdminMfaRequired"] = "true" });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await PasswordLoginAsync(client, admin.Email);
        Assert.Equal(10, (await EnrollAsync(host.Services, client, admin.UserId)).Count);
        var key = await SharedKeyAsync(host.Services, admin.UserId);
        var codes = await StoredRecoveryCodesAsync(host.Services, admin.UserId);

        // The enrolment page no longer shows the key.
        var page = WebUtility.HtmlDecode(await (await client.GetAsync("/Account/EnrollMfa")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("data:image/png;base64,", page);
        Assert.DoesNotContain(string.Join(' ', Enumerable.Range(0, (key.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4)))), page);
        Assert.Contains("déjà active", page);

        // Enrolling again with a valid code hands out nothing.
        var again = await PostFormAsync(client, "/Account/EnrollMfa", new() { ["Code"] = Totp(key) }, "/Account/EnrollMfa");
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal(codes, await StoredRecoveryCodesAsync(host.Services, admin.UserId));

        // Renewing the codes needs the password.
        var wrong = await PostFormAsync(client, "/Mfa/RenewRecoveryCodes", new() { ["MotDePasse"] = "Not-the-password-1!" }, "/Account/EnrollMfa");
        Assert.Contains(MfaController.WrongPassword, WebUtility.HtmlDecode(await wrong.Content.ReadAsStringAsync()));
        Assert.Equal(codes, await StoredRecoveryCodesAsync(host.Services, admin.UserId));

        var right = await PostFormAsync(client, "/Mfa/RenewRecoveryCodes", new() { ["MotDePasse"] = GedFixture.TestPassword }, "/Account/EnrollMfa");
        Assert.Equal(10, System.Text.RegularExpressions.Regex.Matches(WebUtility.HtmlDecode(await right.Content.ReadAsStringAsync()), "<code>[A-Z0-9]{5,}-?[A-Z0-9]*</code>").Count);
        Assert.NotEqual(codes, await StoredRecoveryCodesAsync(host.Services, admin.UserId));
    }

    // --- Shared default password ----------------------------------------------------------------------------------------

    private static Task<IsolatedHost> MailHostAsync() => HostAsync(new() { ["Email:Actif"] = "true" });

    private static Task<int> SetupMailsAsync(IsolatedHost host, string email) =>
        host.ScalarAsync<int>($"SELECT COUNT(*) FROM CourrielsSortants WHERE Destinataire = N'{email}' AND Sujet = N'[GED] Définir votre mot de passe'");

    [Fact]
    public async Task The_default_password_opens_no_session_and_sends_one_link_to_the_account_s_own_mailbox()
    {
        await using var host = await MailHostAsync();
        _ = host.Factory.Server;
        var loaded = await UserAsync(host, RoleNames.AgentBancaire);
        await UpdateAsync(host, loaded.UserId, u => { u.InitialPasswordExpiresAt = DateTime.Now.AddDays(7); u.MustChangePassword = true; });

        var client = host.Factory.CreateAppClient();
        var login = await PasswordLoginAsync(client, loaded.Email);

        Assert.Equal("/Account/Login", login.Headers.Location?.OriginalString);
        Assert.Contains(InitialPasswordSignIn.LinkSentMessage, WebUtility.HtmlDecode(await (await client.GetAsync("/Account/Login")).Content.ReadAsStringAsync()));
        var anyPage = await client.GetAsync("/Notifications");
        Assert.Contains("/Account/Login", anyPage.Headers.Location?.OriginalString ?? ""); // no session
        Assert.Equal(1, await SetupMailsAsync(host, loaded.Email));

        // Typing it again within 15 minutes sends nothing more: a guesser cannot flood the mailbox.
        await PasswordLoginAsync(host.Factory.CreateAppClient(), loaded.Email);
        Assert.Equal(1, await SetupMailsAsync(host, loaded.Email));
    }

    [Fact]
    public async Task An_account_with_its_own_password_signs_in_as_before_even_with_e_mail_on()
    {
        await using var host = await MailHostAsync();
        _ = host.Factory.Server;
        var person = await UserAsync(host, RoleNames.AgentBancaire);

        var client = host.Factory.CreateAppClient();
        var login = await PasswordLoginAsync(client, person.Email);

        Assert.NotEqual("/Account/Login", login.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Notifications")).StatusCode);
        Assert.Equal(0, await SetupMailsAsync(host, person.Email));
    }
}
