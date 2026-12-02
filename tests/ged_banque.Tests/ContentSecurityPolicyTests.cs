using System.Net;
using System.Text;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.6: the CSP is sent on HTML responses only, with a fresh nonce, Report-Only by default and enforced by configuration.</summary>
public sealed class ContentSecurityPolicyTests
{
    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.Single() : null;

    [Fact]
    public async Task Html_pages_carry_the_policy_as_report_only_with_a_fresh_nonce_each_time()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();

        var first = Header(await client.GetAsync("/Account/Login"), "Content-Security-Policy-Report-Only");
        var second = Header(await client.GetAsync("/Account/Login"), "Content-Security-Policy-Report-Only");

        Assert.NotNull(first);
        Assert.Contains("default-src 'self'", first);
        Assert.Contains("object-src 'none'", first);
        Assert.Contains("base-uri 'self'", first);
        Assert.Contains("form-action 'self'", first);
        Assert.Contains("frame-ancestors 'self'", first);
        Assert.Contains("img-src 'self' data:", first);
        Assert.Contains("report-uri /csp-report", first);
        Assert.Matches("script-src 'self' 'nonce-[A-Za-z0-9+/=]{20,}'", first);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", first);
        Assert.NotEqual(first, second); // the nonce changes at every response
        var enforced = (await client.GetAsync("/Account/Login")).Headers.Contains("Content-Security-Policy");
        Assert.False(enforced);
    }

    [Fact]
    public async Task Files_and_plain_responses_carry_no_policy()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();

        foreach (var path in new[] { "/css/site.css", "/js/site.js", "/sante/vivant" })
        {
            var response = await client.GetAsync(path);
            Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"), path);
            Assert.False(response.Headers.Contains("Content-Security-Policy"), path);
        }
    }

    [Fact]
    public async Task Enforce_mode_sends_the_enforced_header_instead_of_the_report_only_one()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Security:ContentSecurityPolicy"] = "Enforce" });
        var response = await host.Factory.CreateAppClient().GetAsync("/Account/Login");

        Assert.NotNull(Header(response, "Content-Security-Policy"));
        Assert.False(response.Headers.Contains("Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public async Task Violation_reports_are_logged_with_the_directive_and_the_blocked_resource_but_never_a_query_string()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();
        var report = """{"csp-report":{"document-uri":"https://ged.test/Account/SetPassword?userId=1&token=SECRETTOKEN","violated-directive":"script-src-elem","blocked-uri":"https://evil.example/x.js"}}""";

        var response = await client.PostAsync("/csp-report", new StringContent(report, Encoding.UTF8, "application/csp-report"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var logged = Assert.Single(host.Factory.LogEntries, e => e.Message.StartsWith("CSP violation"));
        Assert.Equal(LogLevel.Warning, logged.Level);
        Assert.Contains("script-src-elem", logged.Message);
        Assert.Contains("https://evil.example/x.js", logged.Message);
        Assert.Contains("/Account/SetPassword", logged.Message);
        Assert.DoesNotContain("SECRETTOKEN", logged.Message);
    }

    [Fact]
    public async Task Malformed_reports_are_ignored_and_oversized_ones_refused()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();

        var garbage = await client.PostAsync("/csp-report", new StringContent("not json", Encoding.UTF8, "application/csp-report"));
        var huge = await client.PostAsync("/csp-report", new StringContent("{\"csp-report\":{\"blocked-uri\":\"" + new string('x', 20_000) + "\"}}", Encoding.UTF8, "application/csp-report"));

        Assert.Equal(HttpStatusCode.NoContent, garbage.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode);
        Assert.DoesNotContain(host.Factory.LogEntries, e => e.Message.StartsWith("CSP violation"));
    }
}
