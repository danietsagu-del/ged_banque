using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.12: administrators need a second factor; enrolment, sign-in, recovery codes, reset, lockout.</summary>
public sealed class MfaTests
{
    private const string Password = GedFixture.TestPassword;

    private sealed class TestAddressFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Ip", out var ip) && IPAddress.TryParse(ip, out var address))
                    context.Connection.RemoteIpAddress = address;
                await continuation();
            });
            next(app);
        };
    }

    private static Task<IsolatedHost> HostAsync(Dictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string> { ["Security:AdminMfaRequired"] = "true" };
        foreach (var (k, v) in extra ?? []) settings[k] = v;
        return IsolatedHost.CreateAsync(settings, s => s.AddTransient<IStartupFilter, TestAddressFilter>());
    }

    private static async Task<(string Email, string UserId, Guid EmployeId)> UserAsync(IsolatedHost host, string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var id = await GedFixture.CreateUserAsync(host.Services, email, role);
        using var scope = host.Services.CreateScope();
        return (email, id, await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Employes.Where(e => e.UtilisateurId == id).Select(e => e.Id).SingleAsync());
    }

    private static async Task<string> Token(HttpClient client, string url)
    {
        var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
        return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> PasswordLogin(HttpClient client, string email, string ip = "10.0.0.1")
    {
        var page = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
        page.Headers.Add("X-Test-Ip", ip);
        var html = await (await client.SendAsync(page)).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var post = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["Email"] = email, ["MotDePasse"] = Password, ["__RequestVerificationToken"] = token })
        };
        post.Headers.Add("X-Test-Ip", ip);
        return await client.SendAsync(post);
    }

    private static async Task<HttpResponseMessage> SecondStep(HttpClient client, string path, string code, string ip = "10.0.0.1")
    {
        var token = await Token(client, path);
        var post = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["Code"] = code, ["__RequestVerificationToken"] = token })
        };
        post.Headers.Add("X-Test-Ip", ip);
        return await client.SendAsync(post);
    }

    // RFC 6238 (SHA-1, 30 s, 6 digits) from the base32 key, as an authenticator application would.
    private static string Totp(string base32Key)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32Key.Replace(" ", "").ToUpperInvariant().TrimEnd('=').Select(c => Convert.ToString(alphabet.IndexOf(c), 2).PadLeft(5, '0')));
        var key = Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2)).ToArray();
        var counter = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(counter);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0xF;
        var value = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (value % 1_000_000).ToString("D6");
    }

    private static async Task<string> SharedKey(IsolatedHost host, string userId)
    {
        using var scope = host.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return (await users.GetAuthenticatorKeyAsync((await users.FindByIdAsync(userId))!))!;
    }

    private static async Task<List<string>> Enroll(IsolatedHost host, HttpClient client, string userId)
    {
        var page = WebUtility.HtmlDecode(await (await client.GetAsync("/Account/EnrollMfa")).Content.ReadAsStringAsync());
        Assert.Contains("data:image/png;base64,", page);
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var done = await client.PostAsync("/Account/EnrollMfa", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["Code"] = Totp(await SharedKey(host, userId)), ["__RequestVerificationToken"] = token }));
        var html = WebUtility.HtmlDecode(await done.Content.ReadAsStringAsync());
        return Regex.Matches(html, "<code>([A-Z0-9]{5,}-?[A-Z0-9]*)</code>").Select(m => m.Groups[1].Value).ToList();
    }

    [Fact]
    public async Task Enrolment_then_sign_in_with_a_code_then_with_a_recovery_code()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();

        // Signed in with the password only: every admin page leads to the enrolment, and nothing else is reachable.
        Assert.Equal(HttpStatusCode.Redirect, (await PasswordLogin(client, admin.Email)).StatusCode);
        foreach (var url in new[] { "/Supervision", "/Direction", "/User", "/Documents" })
            Assert.Equal("/Account/EnrollMfa", (await client.GetAsync(url)).Headers.Location?.OriginalString);

        var recovery = await Enroll(host, client, admin.UserId);
        Assert.Equal(10, recovery.Count);
        Assert.NotEqual(HttpStatusCode.Redirect, (await client.GetAsync("/Direction")).StatusCode); // enrolled: the admin pages open

        // A fresh sign-in now needs the second step.
        var second = host.Factory.CreateAppClient();
        var step = await PasswordLogin(second, admin.Email);
        Assert.Contains("LoginMfa", step.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await SecondStep(second, "/Account/LoginMfa", Totp(await SharedKey(host, admin.UserId)))).StatusCode);
        Assert.NotEqual(HttpStatusCode.Redirect, (await second.GetAsync("/Direction")).StatusCode);

        // A recovery code works once.
        var third = host.Factory.CreateAppClient();
        await PasswordLogin(third, admin.Email);
        Assert.Equal(HttpStatusCode.Redirect, (await SecondStep(third, "/Account/LoginRecoveryCode", recovery[0])).StatusCode);
        var fourth = host.Factory.CreateAppClient();
        await PasswordLogin(fourth, admin.Email);
        Assert.Equal(HttpStatusCode.OK, (await SecondStep(fourth, "/Account/LoginRecoveryCode", recovery[0])).StatusCode);
    }

    [Fact]
    public async Task Six_wrong_codes_from_six_addresses_lock_the_account_raise_the_alarm_and_even_the_right_code_is_refused()
    {
        await using var host = await HostAsync(new() { ["Security:AlertEmail"] = "securite@africagoldenbank.com" });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var setup = host.Factory.CreateAppClient();
        await PasswordLogin(setup, admin.Email);
        await Enroll(host, setup, admin.UserId);

        for (var i = 0; i < 6; i++)
        {
            var client = host.Factory.CreateAppClient();
            await PasswordLogin(client, admin.Email, $"10.0.1.{i + 1}");
            await SecondStep(client, "/Account/LoginMfa", "000000", $"10.0.1.{i + 1}");
        }

        var last = host.Factory.CreateAppClient();
        var step = await PasswordLogin(last, admin.Email, "10.0.1.99");
        var response = step.StatusCode == HttpStatusCode.Redirect && step.Headers.Location!.OriginalString.Contains("LoginMfa")
            ? await SecondStep(last, "/Account/LoginMfa", Totp(await SharedKey(host, admin.UserId)), "10.0.1.99")
            : step;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // refused: no redirect to a signed-in page

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.NotNull((await db.Users.AsNoTracking().SingleAsync(u => u.Id == admin.UserId)).LockoutEnd);
        Assert.True(await db.AnomaliesLog.AnyAsync(a => a.Description.Contains("deuxième facteur") || a.Description.Contains("codes du deuxième")));
        Assert.True(await db.CourrielsSortants.AnyAsync(c => c.Destinataire == "securite@africagoldenbank.com"));
    }

    [Fact]
    public async Task Wrong_recovery_codes_are_counted_like_wrong_codes()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var setup = host.Factory.CreateAppClient();
        await PasswordLogin(setup, admin.Email);
        await Enroll(host, setup, admin.UserId);

        for (var i = 0; i < 5; i++)
        {
            var client = host.Factory.CreateAppClient();
            await PasswordLogin(client, admin.Email);
            await SecondStep(client, "/Account/LoginRecoveryCode", "WRONGCODE" + i);
        }

        using var scope = host.Services.CreateScope();
        Assert.NotNull((await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == admin.UserId)).LockoutEnd);
    }

    [Fact]
    public async Task The_second_step_from_a_network_that_is_not_allowed_is_refused()
    {
        await using var host = await HostAsync(new()
        {
            ["Security:AdminNetworkRestriction"] = "Enforced", ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16"
        });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var setup = host.Factory.CreateAppClient();
        await PasswordLogin(setup, admin.Email, "10.20.0.5");
        // Enrolled from inside too: an administrator session is checked against the networks on every request.
        await AuthTestSupport.EnrollAsync(host.Services, setup, admin.UserId, "10.20.0.5");

        // Password step from inside, second step from outside (a stolen two-factor cookie replayed elsewhere).
        var client = host.Factory.CreateAppClient();
        await PasswordLogin(client, admin.Email, "10.20.0.5");
        var response = await SecondStep(client, "/Account/LoginMfa", Totp(await SharedKey(host, admin.UserId)), "203.0.113.7");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ResetMfa_rules_self_refused_old_password_dead_mutual_reset_and_recent_email_change()
    {
        await using var host = await HostAsync(new() { ["Security:AdminMfaRequired"] = "false" }); // admins here are usable without MFA
        _ = host.Factory.Server;
        var a = await UserAsync(host, RoleNames.AdministrateurIT);
        var b = await UserAsync(host, RoleNames.AdministrateurIT);
        var c = await UserAsync(host, RoleNames.AdministrateurIT);
        var clientA = host.Factory.CreateAppClient();
        var clientB = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(clientA, a.Email, Password)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(clientB, b.Email, Password)).StatusCode);

        async Task<HttpResponseMessage> Reset(HttpClient client, Guid employe)
        {
            var token = await Token(client, "/Account/ChangePassword");
            return await client.PostAsync($"/User/ResetMfa?employeId={employe}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        }

        async Task<ApplicationUser> Load(string id)
        {
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == id);
        }

        // On oneself: refused.
        await Reset(clientA, a.EmployeId);
        Assert.NotNull((await Load(a.UserId)).PasswordHash);

        // Recent e-mail change on the target: refused.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Users.SingleAsync(u => u.Id == c.UserId)).EmailChangedAt = DateTime.Now;
            await db.SaveChangesAsync();
        }
        await Reset(clientA, c.EmployeId);
        Assert.NotNull((await Load(c.UserId)).PasswordHash);

        // A resets B: B's old password no longer signs in.
        await Reset(clientA, b.EmployeId);
        Assert.Null((await Load(b.UserId)).PasswordHash);
        Assert.Equal(HttpStatusCode.OK, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), b.Email, Password)).StatusCode);

        // B (now unusable, its session also fell) can no longer reset A.
        await Reset(clientB, a.EmployeId);
        Assert.NotNull((await Load(a.UserId)).PasswordHash);
    }

    [Fact]
    public async Task A_repeated_lockout_lasts_twice_as_long_and_a_successful_sign_in_ends_the_series()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var setup = host.Factory.CreateAppClient();
        await PasswordLogin(setup, admin.Email);
        await Enroll(host, setup, admin.UserId);

        async Task<(int Count, TimeSpan Remaining)> LockAndMeasureAsync(int round)
        {
            for (var i = 0; i < 5; i++)
            {
                var client = host.Factory.CreateAppClient();
                await PasswordLogin(client, admin.Email, $"10.0.{round}.{i + 1}");
                await SecondStep(client, "/Account/LoginMfa", "000000", $"10.0.{round}.{i + 1}");
            }

            using var scope = host.Services.CreateScope();
            var user = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == admin.UserId);
            return (user.LockoutCount, user.LockoutEnd!.Value - DateTimeOffset.UtcNow);
        }

        async Task UnlockAsync()
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.Where(u => u.Id == admin.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, (DateTimeOffset?)null).SetProperty(u => u.AccessFailedCount, 0));
        }

        var first = await LockAndMeasureAsync(1);
        Assert.Equal(1, first.Count);
        Assert.InRange(first.Remaining.TotalMinutes, 13, 16);

        await UnlockAsync();
        var second = await LockAndMeasureAsync(2);
        Assert.Equal(2, second.Count);
        Assert.InRange(second.Remaining.TotalMinutes, 28, 31); // twice as long

        await UnlockAsync();
        var good = host.Factory.CreateAppClient();
        await PasswordLogin(good, admin.Email, "10.0.9.9");
        var signedIn = await SecondStep(good, "/Account/LoginMfa", Totp(await SharedKey(host, admin.UserId)), "10.0.9.9");
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        using var scope2 = host.Services.CreateScope();
        Assert.Equal(0, (await scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == admin.UserId)).LockoutCount);
    }

    [Theory]
    [InlineData(0, 15)]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(6, 960)]
    [InlineData(7, 1440)]   // capped at 24 h
    [InlineData(50, 1440)]
    public void The_lockout_duration_doubles_each_time_and_is_capped(int previous, double minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), ged_banque.Security.LockoutPolicy.Duration(previous));

    [Fact]
    public async Task The_two_factor_cookie_is_secure_http_only_and_same_site_lax()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var setup = host.Factory.CreateAppClient();
        await PasswordLogin(setup, admin.Email);
        await Enroll(host, setup, admin.UserId);

        var step = await PasswordLogin(host.Factory.CreateAppClient(), admin.Email);

        var cookie = Assert.Single(step.Headers.GetValues("Set-Cookie"), c => c.StartsWith("Identity.TwoFactorUserId", StringComparison.Ordinal));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
    }

    // Plan 1.12: an administrator without a second factor reaches no administration page, whatever the cookie says: the filter reads the database.
    [Fact]
    public async Task An_administrator_without_a_second_factor_reaches_only_the_enrolment_page_until_enrolled()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await PasswordLogin(client, admin.Email);

        foreach (var page in new[] { "/Supervision", "/User", "/Direction", "/Documents", "/TypeDocument" })
        {
            var response = await client.GetAsync(page);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/Account/EnrollMfa", response.Headers.Location!.OriginalString);
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/EnrollMfa")).StatusCode); // the way out stays open

        // A scripted call gets a status, not a redirect to follow.
        using var ajax = new HttpRequestMessage(HttpMethod.Get, "/Supervision");
        ajax.Headers.Add("X-Requested-With", "XMLHttpRequest");
        Assert.True((await client.SendAsync(ajax)).StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        await Enroll(host, client, admin.UserId);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Supervision")).StatusCode);
    }

    // A user promoted to administrator (here: the role is added in the database, as the promotion does) is forced to enrol at once.
    [Fact]
    public async Task A_promoted_user_is_forced_to_enrol_at_the_next_request()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var editor = await UserAsync(host, RoleNames.Editeur);
        var client = host.Factory.CreateAppClient();
        await PasswordLogin(client, editor.Email);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Documents")).StatusCode);

        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByIdAsync(editor.UserId))!;
            await users.AddToRoleAsync(user, RoleNames.AdministrateurIT);
            await users.UpdateSecurityStampAsync(user);
        }

        host.Factory.Clock.Advance(TimeSpan.FromMinutes(2)); // past the stamp validation interval: the session is re-evaluated

        var after = await client.GetAsync("/Documents");
        Assert.True(after.StatusCode == HttpStatusCode.Redirect
                    && (after.Headers.Location!.OriginalString.Contains("/Account/EnrollMfa") || after.Headers.Location.OriginalString.Contains("/Account/Login")),
            "a promoted user must enrol (or sign in again, then enrol): " + after.StatusCode);
    }
}
