using System.Text.RegularExpressions;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The design system's stylesheets: one shared list loaded by every layout, every file it names present on disk,
/// the extra fonts hosted locally with their licence, and the dark theme reachable only on purpose.
/// </summary>
public sealed class DesignSystemTests
{
    private static string Shared(string file) => Path.Combine(RepositoryPaths.AppProject, "Views", "Shared", file);
    private static string WwwRoot => Path.Combine(RepositoryPaths.AppProject, "wwwroot");

    [Theory]
    [InlineData("_Layout.cshtml")]
    [InlineData("_LayoutAuth.cshtml")]
    [InlineData("_LayoutErreur.cshtml")]
    public void Every_layout_loads_the_design_stylesheets_through_the_shared_partial(string layout)
    {
        var text = File.ReadAllText(Shared(layout));

        Assert.Contains("<partial name=\"_DesignStyles\" />", text);
        Assert.DoesNotContain("rel=\"stylesheet\"", text); // one list of stylesheets, never a second copy that drifts
    }

    [Fact]
    public void Every_stylesheet_of_the_shared_list_exists_and_the_page_styles_come_last()
    {
        var hrefs = Regex.Matches(File.ReadAllText(Shared("_DesignStyles.cshtml")), "href=\"~/([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

        string[] expected =
        [
            "css/inter.css", "css/fonts.css", "lib/bootstrap-icons/font/bootstrap-icons.min.css", "lib/bootstrap/dist/css/bootstrap.min.css",
            "css/design/tokens.css", "css/design/bootstrap-bridge.css", "css/design/base.css", "css/design/shell.css", "css/design/components.css", "css/design/palette.css", "css/design/auth.css", "css/design/lists.css", "css/design/dashboard.css", "css/design/admin.css", "css/design/other-pages.css", "css/design/document.css",
            "css/site.css",
        ];

        Assert.Equal(expected, hrefs); // the order is the cascade: Bootstrap, then the tokens, the bridge over Bootstrap, and the page styles last
        Assert.All(hrefs, href => Assert.True(File.Exists(Path.Combine(WwwRoot, href)), $"missing stylesheet: {href}"));
    }

    [Theory]
    [InlineData("newsreader", "newsreader-latin-wght-normal.woff2")]
    [InlineData("jetbrains-mono", "jetbrains-mono-latin-wght-normal.woff2")]
    public void The_title_and_reference_fonts_are_hosted_locally_with_their_licence(string folder, string file)
    {
        Assert.True(File.Exists(Path.Combine(WwwRoot, "lib", folder, file)));
        Assert.Contains("Open Font License", File.ReadAllText(Path.Combine(WwwRoot, "lib", folder, "LICENSE.txt")));
        Assert.Contains(file, File.ReadAllText(Path.Combine(WwwRoot, "css", "fonts.css")));
    }

    [Fact]
    public void The_dark_theme_applies_only_through_the_data_theme_attribute()
    {
        var tokens = File.ReadAllText(Path.Combine(WwwRoot, "css", "design", "tokens.css"));
        var stylesheets = Directory.EnumerateFiles(Path.Combine(WwwRoot, "css"), "*.css", SearchOption.AllDirectories).Select(File.ReadAllText);

        Assert.Contains(":root[data-theme=\"dark\"]", tokens);
        // The system setting alone must not switch pages that are not ready for it.
        Assert.All(stylesheets, css => Assert.DoesNotContain("prefers-color-scheme", css));
    }

    [Fact]
    public void Keyboard_focus_is_drawn_as_an_outline_that_no_component_rule_can_hide()
    {
        var css = Directory.EnumerateFiles(Path.Combine(WwwRoot, "css"), "*.css", SearchOption.AllDirectories).Select(File.ReadAllText).ToList();

        Assert.Contains(css, text => text.Contains(":focus-visible { outline: 2px solid var(--focus-ring); outline-offset: 2px; }"));
        // A focus style made of a box-shadow is overridden by any component's own box-shadow, and is not drawn in high contrast mode.
        Assert.All(css, text => Assert.DoesNotMatch(@":focus[^{]*\{[^}]*outline(-style|-color)?:\s*(none|0(px)?|transparent)\s*[;}]", text));
    }
}
