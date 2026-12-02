using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.pre, PR 1: authenticated by default, anti-forgery everywhere, sign-in rate limit.</summary>
[Collection(GedCollection.Name)]
public sealed class AccessByDefaultTests(GedFixture fixture)
{
    private IEnumerable<RouteEndpoint> ControllerEndpoints() =>
        fixture.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<ControllerActionDescriptor>() is not null);

    private static string Name(RouteEndpoint endpoint)
    {
        var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!;
        var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
        return $"{action.ControllerName}.{action.ActionName} [{string.Join(",", methods)}]";
    }

    [Fact]
    public void Every_controller_action_declares_its_authorization_explicitly()
    {
        var undeclared = ControllerEndpoints()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null && !e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any())
            .Select(Name).Distinct().ToList();

        Assert.True(undeclared.Count == 0,
            "Add [Authorize] or an explicit [AllowAnonymous] to: " + string.Join(", ", undeclared));
    }

    [Fact]
    public void Only_the_expected_actions_are_anonymous()
    {
        // Update this list in the same PR as any new anonymous page (reset-link pages, MFA login...).
        var anonymous = ControllerEndpoints()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(Name).Distinct().Order().ToList();

        Assert.Equal(
            new[]
            {
                "Account.AccessDenied [GET]",
                "Account.Login [GET]",
                "Account.Login [POST]",
                "Account.LoginMfa [GET]",
                "Account.LoginMfa [POST]",
                "Account.LoginRecoveryCode [GET]",
                "Account.LoginRecoveryCode [POST]",
                "Account.SetPassword [GET]",
                "Account.SetPassword [POST]",
                "Home.CodeStatut []",
                "Home.Error []"
            },
            anonymous);
    }

    [Fact]
    public void Anti_forgery_is_global_and_nothing_opts_out()
    {
        var endpoints = ControllerEndpoints().ToList();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, endpoint =>
        {
            var action = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>()!;
            Assert.Contains(action.FilterDescriptors, f => f.Filter is AutoValidateAntiforgeryTokenAttribute);
            Assert.DoesNotContain(endpoint.Metadata.OfType<IAntiforgeryMetadata>(), m => !m.RequiresValidation);
        });
    }

    [Fact]
    public async Task A_login_post_without_token_is_refused_with_400()
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = "x@africagoldenbank.com",
            ["MotDePasse"] = "whatever"
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Logout_keeps_its_token_and_a_stale_tab_gets_the_session_expired_page()
    {
        var email = $"logout-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        var response = await client.PostAsync("/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>()));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Session expirée", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/Account/AccessDenied")]
    [InlineData("/Home/Error")]
    [InlineData("/Home/CodeStatut?code=404")]
    public async Task Anonymous_pages_stay_reachable(string path)
    {
        var client = fixture.Factory.CreateAppClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
    }

    [Theory]
    [InlineData("/Home/Index")]
    [InlineData("/Home/Privacy")]
    [InlineData("/Documents")]
    [InlineData("/Notifications")]
    [InlineData("/Supervision")]
    public async Task Every_other_page_sends_an_anonymous_visitor_to_the_login_page(string path)
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location?.OriginalString ?? string.Empty);
    }

    [Fact]
    public async Task The_anti_forgery_cookie_is_secure()
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.GetAsync("/Account/Login");

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.Contains("Antiforgery"));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_oversized_login_field_is_refused_and_never_reaches_the_audit_log()
    {
        var auditBefore = await AuditRowCountAsync();
        var client = fixture.Factory.CreateAppClient();

        // 300 characters: above the 254 limit, small enough to reach model validation.
        var tooLong = new string('a', 300) + "@africagoldenbank.com";
        var validation = await PostLoginAsync(client, tooLong, "pass");
        Assert.Equal(HttpStatusCode.OK, validation.StatusCode); // login page redisplayed with the error

        // 5 MB: refused outright (form value limit), whichever layer answers.
        var huge = await PostLoginAsync(client, new string('a', 5 * 1024 * 1024) + "@africagoldenbank.com", "pass");
        Assert.NotEqual(HttpStatusCode.Redirect, huge.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, huge.StatusCode);

        Assert.Equal(auditBefore, await AuditRowCountAsync());
    }

    private async Task<int> AuditRowCountAsync()
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.AuditLogs.CountAsync();
    }

    internal static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetAsync("/Account/Login");
        var html = await page.Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        return await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["MotDePasse"] = password,
            ["__RequestVerificationToken"] = token
        }));
    }
}
