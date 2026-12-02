using System.Diagnostics;
using System.Net;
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

/// <summary>Plan item 1.4: constant answer and time, per-address limits, administrator networks, cookies, returnUrl, unique e-mail.</summary>
public sealed class LoginHardeningTests
{
    private const string Password = GedFixture.TestPassword;

    /// <summary>Lets a test choose the client address of each request (the test server has none).</summary>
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

    private static Task<IsolatedHost> HostAsync(Dictionary<string, string>? settings = null)
    {
        var all = new Dictionary<string, string> { ["Seed:AdminEmail"] = "admin@africagoldenbank.com" };
        foreach (var (key, value) in settings ?? []) all[key] = value;
        return IsolatedHost.CreateAsync(all, services => services.AddTransient<IStartupFilter, TestAddressFilter>());
    }

    private static readonly Dictionary<string, string> EnforcedNetworks = new()
    {
        ["Security:AdminNetworkRestriction"] = "Enforced",
        ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16",
        ["Security:AlertEmail"] = "securite@africagoldenbank.com"
    };

    private static async Task<string> NewUserAsync(IsolatedHost host, string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, role);
        return email;
    }

    private static async Task<HttpResponseMessage> LoginAsync(
        IsolatedHost host, HttpClient client, string email, string password, string? ip = null, string? returnUrl = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/Account/Login" + (returnUrl is null ? "" : "?returnUrl=" + Uri.EscapeDataString(returnUrl)));
        if (ip is not null) request.Headers.Add("X-Test-Ip", ip);
        var page = await client.SendAsync(request);
        var html = await page.Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        var form = new Dictionary<string, string> { ["Email"] = email, ["MotDePasse"] = password, ["__RequestVerificationToken"] = token };
        if (returnUrl is not null) form["ReturnUrl"] = returnUrl;
        var post = new HttpRequestMessage(HttpMethod.Post, "/Account/Login") { Content = new FormUrlEncodedContent(form) };
        if (ip is not null) post.Headers.Add("X-Test-Ip", ip);
        return await client.SendAsync(post);
    }

    private static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // the form again, never a redirect
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        return Regex.Match(html, "validation-summary-errors\"[^>]*><ul><li>(.*?)</li>").Groups[1].Value;
    }

    private static async Task<T> InScopeAsync<T>(IsolatedHost host, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    // --- One answer ---------------------------------------------------------------------------------

    [Fact]
    public async Task Unknown_wrong_disabled_locked_and_passwordless_accounts_all_get_the_same_message()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var client = host.Factory.CreateAppClient();

        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);
        var disabled = await NewUserAsync(host, RoleNames.AgentBancaire);
        var passwordless = await NewUserAsync(host, RoleNames.AgentBancaire);
        await InScopeAsync(host, async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            (await users.FindByEmailAsync(disabled))!.EstActif = false;
            var d = (await users.FindByEmailAsync(disabled))!; d.EstActif = false; await users.UpdateAsync(d);
            await users.RemovePasswordAsync((await users.FindByEmailAsync(passwordless))!);
            return 0;
        });

        var messages = new Dictionary<string, string>
        {
            ["unknown"] = await ErrorOf(await LoginAsync(host, client, "nobody@africagoldenbank.com", Password)),
            ["wrong password"] = await ErrorOf(await LoginAsync(host, client, agent, "Wrong#Pass1")),
            ["disabled"] = await ErrorOf(await LoginAsync(host, client, disabled, Password)),
            ["passwordless"] = await ErrorOf(await LoginAsync(host, client, passwordless, Password))
        };

        // The 6th attempt on an account: locked out, still the same message (even with the right password).
        for (var i = 0; i < 5; i++) await LoginAsync(host, client, agent, "Wrong#Pass1");
        messages["locked, right password"] = await ErrorOf(await LoginAsync(host, client, agent, Password));

        Assert.NotEmpty(messages["unknown"]);
        Assert.All(messages, m => Assert.True(m.Value == messages["unknown"], $"{m.Key}: '{m.Value}'"));
    }

    [Fact]
    public async Task Response_times_do_not_tell_an_existing_account_from_an_unknown_one()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var client = host.Factory.CreateAppClient();
        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);
        var disabled = await NewUserAsync(host, RoleNames.AgentBancaire);
        await InScopeAsync(host, async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var d = (await users.FindByEmailAsync(disabled))!; d.EstActif = false; await users.UpdateAsync(d);
            return 0;
        });

        async Task<double> MedianAsync(string email)
        {
            var times = new List<double>();
            for (var i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                await LoginAsync(host, client, email, "Wrong#Pass1");
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            return times.Order().ElementAt(2);
        }

        await LoginAsync(host, client, "warmup@africagoldenbank.com", "x"); // warms the hasher and the pipeline
        var unknown = await MedianAsync("nobody@africagoldenbank.com");
        var disabledTime = await MedianAsync(disabled);
        var wrong = await MedianAsync(agent);

        // Same order of magnitude (a hash costs tens of milliseconds): never "instant" for an unknown address.
        var all = new[] { unknown, disabledTime, wrong };
        Assert.True(all.Max() / all.Min() < 3, $"unknown {unknown:0} ms, disabled {disabledTime:0} ms, wrong {wrong:0} ms");
    }

    // --- Administrators -----------------------------------------------------------------------------

    [Fact]
    public async Task An_administrator_outside_the_allowed_networks_is_refused_without_counting_a_failure()
    {
        await using var host = await HostAsync(EnforcedNetworks);
        _ = host.Factory.Server;
        var client = host.Factory.CreateAppClient();
        var admin = await NewUserAsync(host, RoleNames.AdministrateurIT);
        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);
        var unknownMessage = await ErrorOf(await LoginAsync(host, client, "nobody@africagoldenbank.com", Password, "10.20.1.1"));

        // Right password from outside: the single message, no redirect, no failure counted.
        for (var i = 0; i < 8; i++)
            Assert.Equal(unknownMessage, await ErrorOf(await LoginAsync(host, client, admin, Password, "203.0.113.9")));
        var user = await InScopeAsync(host, async sp => await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == admin));
        Assert.Equal(0, user.AccessFailedCount);

        // From inside, the same account signs in. The restriction concerns administrators only.
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(host, host.Factory.CreateAppClient(), admin, Password, "10.20.1.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(host, host.Factory.CreateAppClient(), agent, Password, "203.0.113.9")).StatusCode);
    }

    [Fact]
    public async Task Five_failures_on_an_administrator_block_that_address_only_and_raise_the_alarm()
    {
        await using var host = await HostAsync(EnforcedNetworks);
        _ = host.Factory.Server;
        var admin = await NewUserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();

        for (var i = 0; i < 5; i++) await LoginAsync(host, client, admin, "Wrong#Pass1", "10.20.1.1");

        // This address is blocked, even with the right password...
        await ErrorOf(await LoginAsync(host, client, admin, Password, "10.20.1.1"));
        // ... another address of the allowed network signs in, and the account itself was never locked.
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(host, host.Factory.CreateAppClient(), admin, Password, "10.20.2.2")).StatusCode);
        var user = await InScopeAsync(host, async sp => await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == admin));
        Assert.Null(user.LockoutEnd);

        await InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var anomaly = await db.AnomaliesLog.AsNoTracking().SingleAsync(a => a.TypeAnomalie == TypeAnomalie.AccesNonAutorise);
            Assert.Contains(admin, anomaly.Description);
            Assert.Contains("10.20.1.1", anomaly.Description);
            var alert = await db.CourrielsSortants.AsNoTracking().SingleAsync(c => c.Destinataire == "securite@africagoldenbank.com");
            Assert.Contains("10.20.1.1", alert.Corps);
            return 0;
        });
    }

    [Fact]
    public async Task Guessing_spread_over_several_workstations_blocks_the_administrator_account_for_an_hour()
    {
        await using var host = await HostAsync(EnforcedNetworks);
        _ = host.Factory.Server;
        var admin = await NewUserAsync(host, RoleNames.AdministrateurIT);
        const int ceiling = 20; // Security:AdminAccountMaxFailuresPerHour

        // 20 failures from 10 workstations, 2 each: no address ever reaches its own limit of 5.
        for (var i = 0; i < ceiling; i++)
            await LoginAsync(host, host.Factory.CreateAppClient(), admin, "Wrong#Pass1", $"10.20.3.{i % 10 + 1}");

        // From a workstation that never failed, the right password is refused: the account is blocked.
        Assert.NotEqual(HttpStatusCode.Redirect, (await LoginAsync(host, host.Factory.CreateAppClient(), admin, Password, "10.20.4.4")).StatusCode);

        // Another administrator is not affected.
        var other = await NewUserAsync(host, RoleNames.AdministrateurIT);
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(host, host.Factory.CreateAppClient(), other, Password, "10.20.4.4")).StatusCode);

        // The alarm was raised once, by the failure that blocked the account.
        await InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.AnomaliesLog.CountAsync(a => a.TypeAnomalie == TypeAnomalie.AccesNonAutorise && a.Description.Contains(admin)));
            return 0;
        });

        // An hour later the account opens again.
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.Redirect, (await LoginAsync(host, host.Factory.CreateAppClient(), admin, Password, "10.20.4.4")).StatusCode);
    }

    [Fact]
    public async Task An_ipv4_address_and_its_ipv6_transcription_share_one_partition()
    {
        await using var host = await HostAsync(EnforcedNetworks);
        _ = host.Factory.Server;
        var admin = await NewUserAsync(host, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();

        // 3 failures from the IPv4 form and 2 from the mapped IPv6 form block ONE address.
        for (var i = 0; i < 3; i++) await LoginAsync(host, client, admin, "Wrong#Pass1", "10.20.1.1");
        for (var i = 0; i < 2; i++) await LoginAsync(host, client, admin, "Wrong#Pass1", "::ffff:10.20.1.1");

        await ErrorOf(await LoginAsync(host, client, admin, Password, "10.20.1.1"));
        await ErrorOf(await LoginAsync(host, client, admin, Password, "::ffff:10.20.1.1"));
    }

    [Fact]
    public async Task Non_administrators_are_locked_out_by_identity_after_five_failures()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();

        for (var i = 0; i < 5; i++) await LoginAsync(host, client, agent, "Wrong#Pass1");

        var user = await InScopeAsync(host, async sp => await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == agent));
        Assert.NotNull(user.LockoutEnd);
    }

    [Fact]
    public async Task The_request_limiter_uses_one_partition_for_an_address_and_its_transcription()
    {
        await using var host = await HostAsync(new Dictionary<string, string> { ["RateLimiting:LoginPermitLimit"] = "4" });
        _ = host.Factory.Server;
        var client = host.Factory.CreateAppClient();

        var html = await (await client.GetAsync("/Account/Login")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        // The limit applies to the sign-in POST.
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["Email"] = "x.com", ["MotDePasse"] = "Wrong#Pass1", ["__RequestVerificationToken"] = token })
            };
            request.Headers.Add("X-Test-Ip", i % 2 == 0 ? "10.30.0.5" : "::ffff:10.30.0.5");
            statuses.Add((await client.SendAsync(request)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[^1]);
    }

    // --- Proxy ----------------------------------------------------------------------------------------

    [Fact]
    public async Task Forwarded_headers_are_trusted_only_from_the_declared_proxies()
    {
        var settings = new Dictionary<string, string>(EnforcedNetworks)
        {
            ["Network:ProxyMode"] = "Proxied",
            ["Network:KnownProxies:0"] = "10.9.9.9"
        };
        await using var host = await HostAsync(settings);
        _ = host.Factory.Server;
        var admin = await NewUserAsync(host, RoleNames.AdministrateurIT);

        async Task<HttpStatusCode> LoginFromAsync(string proxy)
        {
            var client = host.Factory.CreateAppClient();
            var page = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
            page.Headers.Add("X-Test-Ip", proxy);
            var html = await (await client.SendAsync(page)).Content.ReadAsStringAsync();
            var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var post = new HttpRequestMessage(HttpMethod.Post, "/Account/Login")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["Email"] = admin, ["MotDePasse"] = Password, ["__RequestVerificationToken"] = token })
            };
            post.Headers.Add("X-Test-Ip", proxy);
            post.Headers.Add("X-Forwarded-For", "10.20.5.5"); // the real client, inside the allowed network
            return (await client.SendAsync(post)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.Redirect, await LoginFromAsync("10.9.9.9"));   // the declared proxy: header believed
        Assert.Equal(HttpStatusCode.OK, await LoginFromAsync("203.0.113.50"));      // anybody else: header ignored, outside network
    }

    // --- Redirect, cookies ----------------------------------------------------------------------------

    [Theory]
    [InlineData("//evil.com")]
    [InlineData("https://evil.com/x")]
    [InlineData("/\\evil.com")]
    [InlineData("http://localhost/Documents")]
    public async Task A_return_url_that_is_not_local_is_ignored(string returnUrl)
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);

        var response = await LoginAsync(host, host.Factory.CreateAppClient(), agent, Password, returnUrl: returnUrl);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var target = response.Headers.Location!.OriginalString;
        Assert.DoesNotContain("evil.com", target);
        Assert.StartsWith("/", target);
        Assert.DoesNotContain("//", target.AsSpan(1));
    }

    [Fact]
    public async Task A_local_return_url_is_followed()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);

        var response = await LoginAsync(host, host.Factory.CreateAppClient(), agent, Password, returnUrl: "/Documents/MesDemandes");

        Assert.Equal("/Documents/MesDemandes", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Cookies_are_secure_http_only_same_site_lax_and_the_session_is_not_persistent()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var agent = await NewUserAsync(host, RoleNames.AgentBancaire);
        var client = host.Factory.CreateAppClient();

        var page = await client.GetAsync("/Account/Login");
        var response = await LoginAsync(host, client, agent, Password);

        var cookies = page.Headers.GetValues("Set-Cookie").Concat(response.Headers.GetValues("Set-Cookie")).ToList();
        Assert.Contains(cookies, c => c.StartsWith(".AspNetCore.Antiforgery"));
        var auth = Assert.Single(cookies, c => c.StartsWith(".AspNetCore.Identity.Application"));

        Assert.All(cookies.Where(c => c.StartsWith(".AspNetCore.Antiforgery") || c.StartsWith(".AspNetCore.Identity")), cookie =>
        {
            Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        });
        Assert.DoesNotContain("expires=", auth, StringComparison.OrdinalIgnoreCase); // a session cookie (Q3)
    }

    // --- Unique e-mail --------------------------------------------------------------------------------

    [Fact]
    public async Task Two_accounts_cannot_share_an_address_whatever_its_case()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var email = await NewUserAsync(host, RoleNames.AgentBancaire);

        await InScopeAsync(host, async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var twin = await users.CreateAsync(new ApplicationUser { UserName = "twin-" + email, Email = email.ToUpperInvariant() }, Password);
            Assert.Contains(twin.Errors, e => e.Code == "DuplicateEmail");
            return 0;
        });

        // And the database itself refuses it (a second writer, a script).
        await Assert.ThrowsAsync<DbUpdateException>(() => InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            db.Users.Add(new ApplicationUser { UserName = "raw-" + email, NormalizedUserName = "RAW-" + email.ToUpperInvariant(), Email = email, NormalizedEmail = email.ToUpperInvariant() });
            await db.SaveChangesAsync();
            return 0;
        }));
    }
}
