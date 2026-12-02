using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static ged_banque.Tests.Infrastructure.AuthTestSupport;

namespace ged_banque.Tests;

/// <summary>
/// The account security rules seen through HTTP, where AccountSecurityTests checks them alone: the limits keyed by IPv6 /64 in
/// the real limiters, the stolen administrator session (cookie dropped, one audit row a minute), the 24-hour wait read from the
/// stored date of the last change of address, the alarm of the recovery-code renewal, and the default password's link when the
/// sending fails or when the current link was only shown on a screen.
/// </summary>
public sealed class AccountSecurityWiringTests
{
    private const string Inside = "10.20.0.5";
    private const string Outside = "203.0.113.7";

    private static readonly Dictionary<string, string> AdminNetwork = new()
    {
        ["Security:AdminNetworkRestriction"] = "Enforced", ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16"
    };

    // --- Limits per IPv6 /64 ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_administrator_limiter_counts_a_whole_ipv6_64_network_as_one_client()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);

        // Five wrong passwords, each from another address of the same /64.
        for (var i = 1; i <= AdminLoginLimiter.MaxFailures; i++)
            await PasswordLoginAsync(host.Factory.CreateAppClient(), admin.Email, $"2001:db8:1:2::a{i}", "Not-the-password-1!");

        // The right password from yet another address of that /64 is refused...
        var sameNetwork = await PasswordLoginAsync(host.Factory.CreateAppClient(), admin.Email, "2001:db8:1:2::99");
        Assert.NotEqual(HttpStatusCode.Redirect, sameNetwork.StatusCode);

        // ...and accepted from another /64: the block is the network's, not the whole account's.
        var otherNetwork = await PasswordLoginAsync(host.Factory.CreateAppClient(), admin.Email, "2001:db8:1:3::1");
        Assert.Equal(HttpStatusCode.Redirect, otherNetwork.StatusCode);
    }

    [Fact]
    public async Task The_sign_in_request_limiter_counts_a_whole_ipv6_64_network_as_one_client()
    {
        await using var host = await HostAsync(new() { ["RateLimiting:LoginPermitLimit"] = "3" });
        _ = host.Factory.Server;
        var client = host.Factory.CreateAppClient();

        // The limiter answers before the anti-forgery check: a bare POST is enough to spend a permit.
        async Task<HttpStatusCode> PostFrom(string ip) =>
            (await SendAsync(client, HttpMethod.Post, "/Account/Login", ip, new FormUrlEncodedContent(new Dictionary<string, string>()))).StatusCode;

        for (var i = 1; i <= 3; i++)
            Assert.NotEqual(HttpStatusCode.TooManyRequests, await PostFrom($"2001:db8:5:6::{i}"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostFrom("2001:db8:5:6::4"));
        Assert.NotEqual(HttpStatusCode.TooManyRequests, await PostFrom("2001:db8:5:7::1"));
    }

    // --- Stolen administrator session ---------------------------------------------------------------------------------------

    [Fact]
    public async Task A_stolen_administrator_session_loses_its_cookie_and_one_audit_row_covers_the_minute()
    {
        await using var host = await HostAsync(AdminNetwork);
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var first = host.Factory.CreateAppClient();
        var second = host.Factory.CreateAppClient();
        await PasswordLoginAsync(first, admin.Email, Inside);
        await PasswordLoginAsync(second, admin.Email, Inside);

        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(first, HttpMethod.Get, "/Direction", Outside)).StatusCode);

        // The cookie itself is gone: back inside, the same browser has no session (the new stamp alone would take a minute).
        var back = await SendAsync(first, HttpMethod.Get, "/Direction", Inside);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.Contains("/Account/Login", back.Headers.Location?.OriginalString ?? "");

        // A second cookie of the account replayed within the minute is refused too, without a second audit row.
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(second, HttpMethod.Get, "/Direction", Outside)).StatusCode);
        Assert.Equal(1, await host.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM AuditLogs WHERE Details LIKE N'Session administrateur refusée%' AND Details LIKE N'%{Outside}%'"));
    }

    // --- Promotion after a change of address --------------------------------------------------------------------------------

    [Theory]
    [InlineData(2, false)]   // the address changed 2 hours ago: the promotion waits
    [InlineData(25, true)]   // 25 hours ago: allowed
    public async Task A_promotion_waits_24_hours_after_the_stored_change_of_address(int hoursAgo, bool promoted)
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var now = host.Services.GetRequiredService<TimeProvider>().GetLocalNow().DateTime;
        await UpdateAsync(host, agent.UserId, u => u.EmailChangedAt = now.AddHours(-hoursAgo));
        var client = host.Factory.CreateAppClient();
        await PasswordLoginAsync(client, admin.Email);
        Guid direction;
        using (var scope = host.Services.CreateScope())
            direction = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.Id == agent.EmployeId).Select(e => e.DirectionId).SingleAsync();

        await PostFormAsync(client, "/User/Edit", new()
        {
            ["EmployeId"] = agent.EmployeId.ToString(), ["Nom"] = "Test", ["Prenom"] = "Agent", ["Email"] = agent.Email,
            ["DirectionId"] = direction.ToString(), ["Role"] = RoleNames.AdministrateurIT
        }, $"/User/Edit?employeId={agent.EmployeId}");

        Assert.Equal(promoted ? 1 : 0, await host.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE ur.UserId = '{agent.UserId}' AND r.Name = N'{RoleNames.AdministrateurIT}'"));
    }

    // --- Recovery codes renewal ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Wrong_passwords_on_the_recovery_code_renewal_raise_the_administrator_alarm()
    {
        await using var host = await HostAsync(new() { ["Security:AdminMfaRequired"] = "true" });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await PasswordLoginAsync(client, admin.Email);
        await EnrollAsync(host.Services, client, admin.UserId);

        for (var i = 0; i < AdminLoginLimiter.MaxFailures; i++)
            await PostFormAsync(client, "/Mfa/RenewRecoveryCodes", new() { ["MotDePasse"] = "Not-the-password-1!" }, "/Account/EnrollMfa");

        Assert.Equal(1, await host.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM AnomaliesLog WHERE Description LIKE N'%renouvellement des codes de récupération%' AND Description LIKE N'%{admin.Email}%'"));
    }

    // --- Default password: the link's sending ----------------------------------------------------------------------------

    /// <summary>The real mail queue, made to fail while <see cref="Fail"/> is set.</summary>
    private sealed class FailingSwitch { public bool Fail; }

    private sealed class SwitchableQueue(IFileCourriels inner, FailingSwitch failing) : IFileCourriels
    {
        public Task<CourrielSortant> EnfilerAsync(string destinataire, string sujet, string corps, Guid? notificationId = null,
            CancellationToken ct = default, DateTime? corpsExpireLe = null) =>
            failing.Fail ? throw new InvalidOperationException("The mail queue is down (test).")
                : inner.EnfilerAsync(destinataire, sujet, corps, notificationId, ct, corpsExpireLe);

        public IReadOnlyList<CourrielSortant> Stage(IEnumerable<string> recipients, string subject, string body, Guid? announcementId = null) =>
            inner.Stage(recipients, subject, body, announcementId);
    }

    private static Task<int> SetupMailsAsync(IsolatedHost host, string email) =>
        host.ScalarAsync<int>($"SELECT COUNT(*) FROM CourrielsSortants WHERE Destinataire = N'{email}' AND Sujet = N'[GED] Définir votre mot de passe'");

    private static async Task<(string Email, string UserId, Guid EmployeId)> LoadedAccountAsync(IsolatedHost host)
    {
        var loaded = await UserAsync(host, RoleNames.AgentBancaire);
        await UpdateAsync(host, loaded.UserId, u => { u.InitialPasswordExpiresAt = DateTime.Now.AddDays(7); u.MustChangePassword = true; });
        return loaded;
    }

    [Fact]
    public async Task A_link_that_could_not_be_sent_is_said_so_and_sent_at_the_next_try()
    {
        var failing = new FailingSwitch { Fail = true };
        await using var host = await HostAsync(new() { ["Email:Actif"] = "true" }, services =>
            services.AddScoped<IFileCourriels>(sp => new SwitchableQueue(ActivatorUtilities.CreateInstance<FileCourriels>(sp), failing)));
        _ = host.Factory.Server;
        var loaded = await LoadedAccountAsync(host);

        var client = host.Factory.CreateAppClient();
        var login = await PasswordLoginAsync(client, loaded.Email);
        Assert.Equal("/Account/Login", login.Headers.Location?.OriginalString);
        var page = WebUtility.HtmlDecode(await (await client.GetAsync("/Account/Login")).Content.ReadAsStringAsync());
        Assert.Contains(InitialPasswordSignIn.LinkNotSentMessage, page);
        Assert.DoesNotContain(InitialPasswordSignIn.LinkSentMessage, page);
        Assert.Contains("/Account/Login", (await client.GetAsync("/Notifications")).Headers.Location?.OriginalString ?? ""); // no session
        Assert.Equal(0, await SetupMailsAsync(host, loaded.Email));
        Assert.Equal(1, await host.ScalarAsync<int>(
            $"SELECT COUNT(*) FROM AuditLogs WHERE Details = N'Mot de passe par défaut : pas de session ; l''envoi du lien de définition a échoué.'"));

        // The queue is back within the 15 minutes: the link issued without its mail does not stop the next sending.
        failing.Fail = false;
        await PasswordLoginAsync(host.Factory.CreateAppClient(), loaded.Email);
        Assert.Equal(1, await SetupMailsAsync(host, loaded.Email));
    }

    [Fact]
    public async Task A_link_only_shown_on_a_screen_does_not_stop_the_e_mail_of_a_first_sign_in()
    {
        await using var host = await HostAsync(new() { ["Email:Actif"] = "true" });
        _ = host.Factory.Server;
        var loaded = await LoadedAccountAsync(host);
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
            await scope.ServiceProvider.GetRequiredService<IPasswordSetupLinkService>().IssueAsync((await users.FindByIdAsync(loaded.UserId))!, SetupLinkChannel.Screen);
        }

        var client = host.Factory.CreateAppClient();
        await PasswordLoginAsync(client, loaded.Email);

        Assert.Equal(1, await SetupMailsAsync(host, loaded.Email));
        Assert.Contains(InitialPasswordSignIn.LinkSentMessage, WebUtility.HtmlDecode(await (await client.GetAsync("/Account/Login")).Content.ReadAsStringAsync()));
    }
}
