using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The compliance reports page keeps the design rules: no inline style, and exactly one main heading in every report.</summary>
public sealed class CompliancePageDesignTests
{
    [Fact]
    public void The_compliance_view_holds_no_inline_style_and_no_style_block()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", "ComplianceReports", "Index.cshtml"));

        Assert.DoesNotContain("style=\"", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<style", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Every_compliance_report_answers_an_administrator_with_exactly_one_main_heading()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");

        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        var problems = new List<string>();
        foreach (var url in new[] { "/Conformite", "/Conformite?rapport=acces", "/Conformite?rapport=journal", "/Conformite?du=2026-11-10&au=2026-11-01" })
        {
            var response = await client.GetAsync(url);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                problems.Add($"{url}: {(int)response.StatusCode}");
                continue;
            }

            var headings = Regex.Matches(await response.Content.ReadAsStringAsync(), "<h1[\\s>]").Count;
            if (headings != 1) problems.Add($"{url}: {headings} main heading(s)");
        }

        Assert.Empty(problems);
    }
}
