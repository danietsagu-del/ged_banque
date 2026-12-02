using System.Text.RegularExpressions;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.6: no executable inline script and no inline event handler remains, which is what lets the CSP forbid them.</summary>
public sealed class NoInlineScriptTests
{
    private static IEnumerable<(string Path, string Text)> Views() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryPaths.AppProject, "Views"), "*.cshtml", SearchOption.AllDirectories)
            .Select(f => (Path: f, Text: File.ReadAllText(f)));

    [Fact]
    public void No_view_holds_an_executable_inline_script()
    {
        // A script with a src, or a data block (type="application/json"), is not executable inline code.
        var offenders = Views().Where(v => Regex.IsMatch(v.Text, @"<script(?![^>]*\b(src=|type=""application/json""))[^>]*>")).Select(v => v.Path).ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void No_view_holds_an_inline_event_handler()
    {
        var offenders = Views().Where(v => Regex.IsMatch(v.Text, @"\son(click|submit|change|load|error|input|focus|blur|keyup|keydown|mouseover)\s*=", RegexOptions.IgnoreCase))
            .Select(v => v.Path).ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void No_view_or_stylesheet_loads_anything_from_outside_the_site()
    {
        var files = Views()
            .Concat(Directory.EnumerateFiles(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css"), "*.css", SearchOption.AllDirectories).Select(f => (Path: f, Text: File.ReadAllText(f))));
        var offenders = files.Where(v => Regex.IsMatch(v.Text, @"(src|href)=""https?://(?!icons\.getbootstrap\.com)|url\(\s*['""]?https?://")).Select(v => v.Path).ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Chart_js_is_loaded_by_the_supervision_page_only()
    {
        var users = Views().Where(v => v.Text.Contains("chartjs/chart.umd")).Select(v => Path.GetFileName(Path.GetDirectoryName(v.Path))!).ToList();

        Assert.Equal(["Supervision"], users);
    }

    [Fact]
    public void The_Inter_font_is_hosted_locally()
    {
        var root = Path.Combine(RepositoryPaths.AppProject, "wwwroot");

        Assert.True(File.Exists(Path.Combine(root, "lib", "inter", "inter-latin.woff2")));
        Assert.True(File.Exists(Path.Combine(root, "lib", "inter", "LICENSE.txt")));
        Assert.Contains("inter-latin.woff2", File.ReadAllText(Path.Combine(root, "css", "inter.css")));
    }
}
