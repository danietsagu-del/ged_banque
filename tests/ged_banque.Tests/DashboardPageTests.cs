using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The supervision dashboard and the coherence page: one main heading each, gauges as native progress bars (no inline width),
/// no inline style left, and no stray text after the scripts section.
/// </summary>
public sealed class DashboardPageTests
{
    private static string View(string name) => Path.Combine(RepositoryPaths.AppProject, "Views", "Supervision", name);

    [Fact]
    public void The_dashboard_views_carry_no_inline_style_and_nothing_after_the_scripts()
    {
        foreach (var name in new[] { "Index.cshtml", "Coherence.cshtml", "_PagerCoherence.cshtml" })
        {
            var text = File.ReadAllText(View(name));
            Assert.DoesNotContain("style=\"", text);
            Assert.DoesNotContain("<style", text);
        }

        // The page ends with its scripts section: a word left after it would show at the bottom of the page.
        Assert.EndsWith("}", File.ReadAllText(View("Index.cshtml")).TrimEnd());
    }

    [Fact]
    public async Task The_dashboard_and_the_coherence_page_have_one_main_heading_and_the_gauges_are_progress_bars()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        await PublishedDocuments.CreateAsync(host, "Note A");
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        var admin = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(admin, email, GedFixture.TestPassword)).StatusCode);

        var dashboard = await (await admin.GetAsync("/Supervision")).Content.ReadAsStringAsync();
        Assert.Single(Regex.Matches(dashboard, "<h1[ >]"));
        Assert.Matches("<progress class=\"ged-dash-gauge is-(ok|warning|danger)\" value=\"[0-9.]+\" max=\"100\"", dashboard);
        Assert.Contains("<progress class=\"ged-dash-share\"", dashboard); // one share bar per direction

        var coherence = await (await admin.GetAsync("/Supervision/Coherence")).Content.ReadAsStringAsync();
        Assert.Single(Regex.Matches(coherence, "<h1[ >]"));
    }
}
