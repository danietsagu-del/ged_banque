using System.Net;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.6: the security headers are on every kind of response.</summary>
[Collection(GedCollection.Name)]
public sealed class SecurityHeaderTests(GedFixture fixture)
{
    [Theory]
    [InlineData("/Account/Login")]            // a page
    [InlineData("/css/site.css")]             // a static file
    [InlineData("/Home/CodeStatut?code=404")] // an error page
    [InlineData("/sante/vivant")]             // health
    [InlineData("/Documents")]                // a redirect to the login page
    public async Task Every_response_carries_the_security_headers(string path)
    {
        var response = await fixture.Factory.CreateAppClient().GetAsync(path);

        Assert.Equal("nosniff", Single(response, "X-Content-Type-Options"));
        Assert.Equal("same-origin", Single(response, "Referrer-Policy"));
        Assert.Equal("SAMEORIGIN", Single(response, "X-Frame-Options"));
        Assert.Contains("camera=()", Single(response, "Permissions-Policy"));
        Assert.Contains("geolocation=()", Single(response, "Permissions-Policy"));
    }

    [Fact]
    public async Task Strict_transport_security_is_off_unless_configured()
    {
        var response = await fixture.Factory.CreateAppClient().GetAsync("/Account/Login");

        Assert.False(response.Headers.Contains("Strict-Transport-Security"));
    }

    private static string Single(HttpResponseMessage response, string name) =>
        Assert.Single(response.Headers.GetValues(name));
}
