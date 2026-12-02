using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The application shell: the menu state computed alone (ShellNavigation), then the rendered shell: the theme set before the first
/// paint, the breadcrumb, the palette offered only to a signed-in person, the search that still works without script, and partials
/// without inline styles or scripts.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class ShellTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // --- ShellNavigation ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Espace", "Index", true, "Documents", true, false, false)]
    [InlineData("Documents", "MesDemandes", false, "Documents", true, false, false)]
    [InlineData("Categorie", "Index", true, "Paramétrage", false, true, false)]
    [InlineData("TypeDocument", "Edit", true, "Paramétrage", false, true, false)]
    [InlineData("User", "Index", true, "Administration", false, false, true)]
    [InlineData("Supervision", "Index", true, "Administration", false, false, true)]
    [InlineData("AuditLog", "Index", true, "Administration", false, false, true)]
    [InlineData("ComplianceReports", "Index", true, "Administration", false, false, true)]
    public void Each_page_opens_the_folder_that_holds_it_and_names_it_in_the_breadcrumb(
        string controller, string action, bool admin, string section, bool documents, bool settings, bool administration)
    {
        var nav = ShellNavigation.For(controller, action, admin);

        Assert.Equal(section, nav.Section);
        Assert.Equal(documents, nav.DocumentsOpen);
        Assert.Equal(settings, nav.SettingsActive);
        Assert.Equal(administration, nav.AdministrationActive);
    }

    [Theory]
    [InlineData("User", "EditProfile")]   // the profile belongs to no folder
    [InlineData("Notifications", "Index")]
    [InlineData("Home", "Index")]
    [InlineData("Account", "AccessDenied")] // a refused page is nobody's folder
    [InlineData("Unknown", "Index")]        // a controller added later names no section until it is placed in a folder
    public void Pages_outside_the_folders_keep_documents_open_and_name_no_section(string controller, string action)
    {
        var nav = ShellNavigation.For(controller, action, isAdministrator: true);

        Assert.True(nav.DocumentsOpen);
        Assert.Null(nav.Section);
        Assert.False(nav.UsersPage);
    }

    [Fact]
    public void Administration_pages_reached_by_another_role_open_no_administration_folder()
    {
        var nav = ShellNavigation.For("Supervision", "Index", isAdministrator: false);

        Assert.False(nav.AdministrationActive);
        Assert.True(nav.DocumentsOpen);
    }

    [Fact]
    public void Users_page_is_the_user_controller_except_the_profile()
    {
        Assert.True(ShellNavigation.For("User", "Edit", true).UsersPage);
        Assert.False(ShellNavigation.For("User", "EditProfile", true).UsersPage);
        Assert.True(ShellNavigation.For("User", "EditProfile", true).DocumentsActive is false);
    }

    // --- Rendered shell -----------------------------------------------------------------------------------------------------

    private async Task<HttpClient> SignInAsync(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role, "AUD");
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_theme_is_set_by_a_blocking_script_before_any_stylesheet()
    {
        var html = await PageAsync(await SignInAsync(RoleNames.AgentBancaire), "/espace/notes-de-service");
        var head = html[..html.IndexOf("</head>", StringComparison.Ordinal)];

        var boot = Regex.Match(head, "<script src=\"/js/shell/theme-boot\\.js[^\"]*\"></script>");
        Assert.True(boot.Success, "theme-boot.js is not in <head>");
        Assert.True(boot.Index < head.IndexOf("rel=\"stylesheet\"", StringComparison.Ordinal), "theme-boot.js must run before the first stylesheet");
        Assert.DoesNotContain(" defer", boot.Value);
        Assert.DoesNotContain(" async", boot.Value);
    }

    [Fact]
    public async Task A_signed_in_page_has_the_breadcrumb_the_palette_and_the_theme_switch()
    {
        var html = await PageAsync(await SignInAsync(RoleNames.AdministrateurIT), "/Categorie");

        var crumbs = Regex.Match(html, "<nav class=\"ged-crumbs\"[^>]*>(.*?)</nav>", RegexOptions.Singleline);
        Assert.True(crumbs.Success);
        Assert.Contains("Paramétrage", crumbs.Groups[1].Value);
        Assert.Contains("aria-current=\"page\"", crumbs.Groups[1].Value);

        Assert.Contains("<dialog class=\"ged-palette\" id=\"gedPalette\"", html);
        Assert.Contains("data-search-url=\"/Documents\"", html);
        Assert.Contains("data-theme-toggle", html);
        Assert.Contains("src=\"/js/shell/palette.js", html);
        Assert.Contains("src=\"/js/shell/nav-indicator.js", html);

        // Without script the search is still the plain form; the palette's button waits hidden until the script shows it.
        var form = Regex.Match(html, "<form [^>]*data-palette-fallback[^>]*>").Value;
        Assert.Contains("action=\"/Documents\"", form);
        Assert.Contains("method=\"get\"", form);
        Assert.Contains("name=\"MotCle\"", html);
        var trigger = Regex.Match(html, "<button [^>]*data-palette-open[^>]*>").Value;
        Assert.Contains("hidden", trigger);
    }

    [Fact]
    public async Task The_current_link_of_the_menu_is_marked_for_assistive_technology()
    {
        var html = await PageAsync(await SignInAsync(RoleNames.AdministrateurIT), "/Direction");

        var current = Regex.Matches(html, "<a class=\"ged-nav-link[^\"]*\"[^>]*aria-current=\"page\"[^>]*>");
        Assert.Single(current);
        Assert.Contains("href=\"/Direction\"", current[0].Value);
    }

    [Fact]
    public async Task A_page_seen_without_signing_in_offers_no_palette()
    {
        var response = await fixture.Factory.CreateAppClient().GetAsync("/Account/AccessDenied");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // rendered by _Layout, signed out
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("ged-content--bare", html);

        Assert.DoesNotContain("gedPalette", html);
        Assert.DoesNotContain("/js/shell/palette.js", html);
    }

    [Fact]
    public void Page_transition_names_are_set_only_while_a_transition_runs()
    {
        // A permanent view-transition-name makes the block a stacking context: a Bootstrap modal inside the content would sit
        // under its backdrop (the backdrop is appended to <body>) and could not be clicked.
        var css = Regex.Replace(File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css", "design", "shell.css")), @"/\*.*?\*/", "", RegexOptions.Singleline);
        var named = Regex.Matches(css, @"([^{};]+)\{[^}]*view-transition-name:\s*(?!none)[\w-]+")
            .Select(m => m.Groups[1].Value.Trim()).ToList();

        Assert.NotEmpty(named);
        Assert.All(named, selector => Assert.StartsWith(".ged-vt-page ", selector));
    }

    [Fact]
    public void The_shell_scripts_never_insert_html_or_style_attributes()
    {
        var folder = Path.Combine(RepositoryPaths.AppProject, "wwwroot", "js", "shell");

        Assert.All(Directory.GetFiles(folder, "*.js"), file =>
        {
            var text = File.ReadAllText(file);
            foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "setAttribute(\"style\"" })
                Assert.DoesNotContain(sink, text);
        });
    }

    [Fact]
    public void The_shell_partials_carry_no_inline_style_or_script()
    {
        var folder = Path.Combine(RepositoryPaths.AppProject, "Views", "Shared", "Shell");
        var partials = Directory.GetFiles(folder, "*.cshtml");

        Assert.Equal(3, partials.Length);
        Assert.All(partials, file =>
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("style=\"", text);
            Assert.DoesNotContain("<script", text);
        });
        Assert.DoesNotContain("style=\"", File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", "Shared", "_Layout.cshtml")));
    }
}
