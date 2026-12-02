using System.Net;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

[Collection(GedCollection.Name)]
public sealed class LoginTests(GedFixture fixture)
{
    [Fact]
    public async Task Admin_can_log_in_through_the_real_login_page()
    {
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var client = fixture.Factory.CreateAppClient();

        var login = await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.DoesNotContain("/Account/Login", login.Headers.Location?.OriginalString ?? string.Empty);

        // The session cookie is accepted on a protected page.
        var landing = await client.GetAsync(login.Headers.Location);
        Assert.NotEqual(HttpStatusCode.Redirect, landing.StatusCode);
    }

    [Fact]
    public async Task Wrong_password_stays_on_the_login_page()
    {
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.AgentBancaire);
        var client = fixture.Factory.CreateAppClient();

        var login = await GedFixture.LoginAsync(client, email, "Wrong-Password_1");

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Protected_page_requires_authentication()
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.GetAsync("/Documents");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location?.OriginalString ?? string.Empty);
    }
}
