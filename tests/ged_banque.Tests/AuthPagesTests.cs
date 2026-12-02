using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The pages outside the application (sign-in, second factor, passwords, enrolment): one layout with the brand panel, the theme set
/// before the first paint, no inline style anywhere, no link that leads nowhere, and accessible controls on the sign-in form.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class AuthPagesTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static string Views(params string[] parts) => Path.Combine([RepositoryPaths.AppProject, "Views", .. parts]);

    private async Task<string> SignInPageAsync()
    {
        var response = await fixture.Factory.CreateAppClient().GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public void The_auth_pages_carry_no_inline_style()
    {
        var files = Directory.GetFiles(Views("Account"), "*.cshtml")
            .Append(Views("Shared", "_LayoutAuth.cshtml"))
            .Concat(Directory.GetFiles(Views("Shared", "Auth"), "*.cshtml"))
            .ToList();

        Assert.True(files.Count >= 9, string.Join(", ", files));
        Assert.All(files, file =>
        {
            var text = File.ReadAllText(file);
            Assert.False(text.Contains("style=\"", StringComparison.Ordinal), $"inline style in {Path.GetFileName(file)}");
            Assert.False(text.Contains("<style", StringComparison.Ordinal), $"<style> block in {Path.GetFileName(file)}");
        });
    }

    [Fact]
    public async Task The_sign_in_page_sets_the_theme_before_any_stylesheet_and_shows_the_brand_panel()
    {
        var html = await SignInPageAsync();
        var head = html[..html.IndexOf("</head>", StringComparison.Ordinal)];

        var boot = head.IndexOf("/js/shell/theme-boot.js", StringComparison.Ordinal);
        Assert.True(boot > 0, "theme-boot.js is not in <head>");
        Assert.True(boot < head.IndexOf("rel=\"stylesheet\"", StringComparison.Ordinal));
        Assert.Contains("class=\"ged-auth__art\"", html);
        Assert.Contains("class=\"ged-auth-card", html);
    }

    [Fact]
    public async Task The_sign_in_form_keeps_its_fields_and_offers_accessible_controls()
    {
        var html = await SignInPageAsync();

        // The fields the controller binds and the probes use.
        Assert.Contains("name=\"Email\"", html);
        Assert.Matches("<input [^>]*id=\"pwd\"[^>]*name=\"MotDePasse\"|<input [^>]*name=\"MotDePasse\"[^>]*id=\"pwd\"", html);
        Assert.Contains("<label for=\"pwd\">Mot de passe</label>", html);
        Assert.Contains("name=\"__RequestVerificationToken\"", html);

        var toggle = Regex.Match(html, "<button [^>]*data-password-toggle[^>]*>").Value;
        Assert.Contains("id=\"togglePwd\"", toggle);
        Assert.Contains("aria-label=\"Afficher le mot de passe\"", toggle);
        Assert.Contains("aria-pressed=\"false\"", toggle);
        // The Caps Lock hint is announced when it appears, and describes the field only while shown (set by login.js).
        Assert.Matches("<p class=\"ged-caps\" id=\"capsHint\" role=\"status\" hidden>", html);
        Assert.DoesNotContain("aria-describedby=\"capsHint\"", html);
    }

    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/Account/SetPassword")] // an invalid link: the page still has its title
    public async Task Each_page_outside_the_application_has_exactly_one_main_heading(string url)
    {
        var response = await fixture.Factory.CreateAppClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Single(Regex.Matches(await response.Content.ReadAsStringAsync(), "<h1[ >]"));
    }

    [Fact]
    public async Task The_sign_in_page_has_no_link_that_leads_nowhere_and_says_how_to_recover_a_password()
    {
        var html = await SignInPageAsync();

        Assert.DoesNotContain("href=\"#\"", html);
        Assert.Contains("<summary>Mot de passe oublié ?</summary>", html);
        Assert.Contains("Demandez à l'administrateur de la GED de vous envoyer un lien", html);
    }
}
