using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The remaining application pages (guide, publication forms, import, mass archiving, announcements, e-mail history, access and error
/// pages): no inline style anywhere, the error layout sets the theme before the styles (and still touches no database), and the
/// pages keep exactly one main heading.
/// </summary>
public sealed class OtherPagesDesignTests
{
    private static readonly string[] ViewFiles =
    [
        "GuideUtilisation/Index.cshtml", "GuideUtilisation/Gerer.cshtml", "GuideUtilisation/Previsualiser.cshtml",
        "Documents/Create.cshtml", "Documents/PublierNouvelleVersion.cshtml", "Documents/Importer.cshtml",
        "Documents/ConfirmerArchivageMasse.cshtml", "Documents/Annoncer.cshtml", "Documents/HistoriqueMails.cshtml", "Documents/AccesArchiveRequis.cshtml",
        "Shared/_AnnouncementCompose.cshtml", "Shared/_AnnouncementInvitation.cshtml", "Account/AccessDenied.cshtml",
        "Shared/Error.cshtml", "Home/CodeStatut.cshtml", "Shared/_LayoutErreur.cshtml",
    ];

    private static string ViewText(string relative) =>
        File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", relative.Replace('/', Path.DirectorySeparatorChar)));

    [Fact]
    public void The_confirmation_notice_of_the_mass_archiving_fades_away_by_itself()
    {
        var view = ViewText("Documents/ConfirmerArchivageMasse.cshtml");
        Assert.Matches("<div class=\"ged-alert ged-alert-warning\"[^>]*data-auto-dismiss=\"8\"", view);

        var script = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "js", "site.js"));
        Assert.Contains("data-auto-dismiss", script);
        Assert.Contains("ged-dismissing", script);
        var css = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css", "design", "components.css"));
        Assert.Contains(".ged-dismissing", css);
    }

    [Fact]
    public void The_information_messages_fade_away_by_themselves_and_the_warnings_and_errors_stay()
    {
        // The notices that only inform (nothing to do): they go away after a few seconds.
        Assert.Contains("data-auto-dismiss=\"6\">@report.EmptyMessage", ViewText("ComplianceReports/Index.cshtml"));
        Assert.Contains("class=\"ged-cp-note\" data-auto-dismiss=\"6\"", ViewText("ComplianceReports/Index.cshtml"));
        foreach (var view in new[] { "AuditLog/Index.cshtml", "DemandesAcces/Index.cshtml", "Documents/MesDemandes.cshtml", "Supervision/Index.cshtml" })
            Assert.Matches("<tr data-auto-dismiss=\"6\"><td colspan=\"\\d\" class=\"ged-table-empty\"", ViewText(view));
        Assert.Matches("ged-alert ged-alert-info\" role=\"status\" data-auto-dismiss=\"8\"", ViewText("Documents/Details.cshtml"));

        // What asks for an action or reports a problem never disappears by itself: no error or warning alert carries the attribute.
        var offenders = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.AppProject, "Views"), "*.cshtml", SearchOption.AllDirectories)
            .Where(f => Regex.IsMatch(File.ReadAllText(f), "ged-alert-(danger|warning)[^>]*data-auto-dismiss"))
            .Where(f => !f.EndsWith("ConfirmerArchivageMasse.cshtml")) // the one warning that fades on purpose (8 s)
            .Select(Path.GetFileName).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void None_of_these_views_carries_an_inline_style_or_a_style_block()
    {
        var offenders = ViewFiles.Where(file => Regex.IsMatch(ViewText(file), "style=\"|<style", RegexOptions.IgnoreCase)).ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_error_layout_sets_the_theme_before_the_design_stylesheets_and_touches_nothing_that_needs_the_database()
    {
        var layout = ViewText("Shared/_LayoutErreur.cshtml");

        var theme = layout.IndexOf("<script src=\"~/js/shell/theme-boot.js\" asp-append-version=\"true\"></script>", StringComparison.Ordinal);
        var styles = layout.IndexOf("<partial name=\"_DesignStyles\" />", StringComparison.Ordinal);
        Assert.True(theme >= 0, "the error layout must load the theme script");
        Assert.True(styles > theme, "the theme script must come before the design stylesheets (no flash of the other theme)");
        Assert.DoesNotContain("@inject", layout);
        Assert.DoesNotContain("User.", layout);
        Assert.DoesNotContain("<partial name=\"~/Views/Shared/Shell", layout);
        // Nothing that may reach the database: no view component, no other partial than the stylesheets.
        Assert.DoesNotContain("<vc:", layout);
        Assert.DoesNotContain("Component.", layout);
        Assert.DoesNotContain("Html.Partial", layout);
        Assert.All(Regex.Matches(layout, "<partial name=\"([^\"]+)\"").Select(m => m.Groups[1].Value), name => Assert.Equal("_DesignStyles", name));
    }

    [Fact]
    public async Task The_pages_answer_with_exactly_one_main_heading()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        var editor = $"editor-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, admin, RoleNames.AdministrateurIT, "AUD");
        await GedFixture.CreateUserAsync(host.Services, editor, RoleNames.Editeur, "AUD");
        var adminClient = host.Factory.CreateAppClient();
        var editorClient = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(adminClient, admin, GedFixture.TestPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(editorClient, editor, GedFixture.TestPassword)).StatusCode);

        async Task AssertOneHeadingAsync(HttpClient client, string url)
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} answered {(int)response.StatusCode}");
            Assert.True(Regex.Matches(await response.Content.ReadAsStringAsync(), "<h1[ >]").Count == 1, $"{url} must have exactly one <h1>");
        }

        await AssertOneHeadingAsync(adminClient, "/GuideUtilisation");
        await AssertOneHeadingAsync(adminClient, "/GuideUtilisation/Gerer");
        await AssertOneHeadingAsync(editorClient, "/GuideUtilisation");
        await AssertOneHeadingAsync(editorClient, "/espace/notes-de-service/Create");
        await AssertOneHeadingAsync(adminClient, "/Documents/Create");
        await AssertOneHeadingAsync(adminClient, "/Documents/HistoriqueMails");
        await AssertOneHeadingAsync(adminClient, "/espace/notes-de-service/Importer");
        await AssertOneHeadingAsync(adminClient, "/Account/AccessDenied");
        await AssertOneHeadingAsync(host.Factory.CreateAppClient(), "/Home/CodeStatut?code=404");
        await AssertOneHeadingAsync(host.Factory.CreateAppClient(), "/Home/Error");
    }
}
