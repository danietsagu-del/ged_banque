using System.Net;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

[Collection(GedCollection.Name)]
public sealed class SmokeTests(GedFixture fixture)
{
    [Fact]
    public async Task Root_redirects_to_the_login_page()
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Login_page_is_served()
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.GetAsync("/Account/Login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/Identity/Account/Login")]
    [InlineData("/Identity/Account/Register")]
    [InlineData("/Identity/Account/Manage")]
    public async Task Identity_default_ui_is_gone(string path)
    {
        // An anonymous visitor is sent to the login page (everything is authenticated by default) and never
        // gets the page; a signed-in user gets 404 because the pages no longer exist.
        var anonymous = fixture.Factory.CreateAppClient();
        Assert.NotEqual(HttpStatusCode.OK, (await anonymous.GetAsync(path)).StatusCode);

        var email = $"identity-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var signedIn = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(signedIn, email, GedFixture.TestPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await signedIn.GetAsync(path)).StatusCode);
    }
}
