using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The reading page keeps its presentation scripts small and safe: the immersive button and the reading thread are rendered, the
/// scripts build no markup from text, the progress is measured on the viewer's container (never the window), and the title morph
/// names an element only while a transition runs.
/// </summary>
public sealed class ReaderDesignTests
{
    private static string Js(params string[] parts) =>
        File.ReadAllText(Path.Combine([RepositoryPaths.AppProject, "wwwroot", .. parts]));

    // A "//" right after ":" or a quote belongs to a string (a URL such as the SVG namespace), not to a comment.
    private static string WithoutComments(string source) =>
        Regex.Replace(Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline), @"(?<![:""'])//[^\n]*", "");

    [Fact]
    public async Task The_preview_of_a_pdf_renders_the_immersive_button_the_thread_and_loads_reader_js()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Lecture immersive du test");
        var versionId = await host.ScalarAsync<Guid>($"SELECT Id FROM Versions WHERE DocumentId = '{doc.DocumentId}'");
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        var response = await client.GetAsync($"/Documents/Previsualiser?versionId={versionId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Matches(@"<button[^>]*data-reader-immersive[^>]*aria-pressed=""false""[^>]*>", html);
        Assert.Contains("Lecture immersive", html);
        Assert.Contains("data-reader-thread", html);
        Assert.Matches(@"<[^>]*data-reader-thread[^>]*aria-hidden=""true""", html);
        Assert.Matches(@"role=""status""[^>]*aria-live=""polite""[^>]*data-reader-status", html);
        Assert.Matches(@"<script src=""/js/pages/reader\.js\?v=[^""]+""></script>", html);
        Assert.Single(Regex.Matches(html, "<h1[ >]"));
    }

    [Fact]
    public void The_reading_scripts_build_no_markup_from_text()
    {
        foreach (var file in new[] { Js("js", "pages", "reader.js"), Js("js", "shell", "morph.js") })
        {
            var code = WithoutComments(file);
            Assert.DoesNotContain("innerHTML", code);
            Assert.DoesNotContain("outerHTML", code);
            Assert.DoesNotContain("insertAdjacentHTML", code);
            Assert.DoesNotContain("document.write", code);
            Assert.DoesNotContain("eval(", code);
            Assert.DoesNotContain("setAttribute(\"style\"", code);
        }
    }

    [Fact]
    public void The_reader_measures_the_viewer_container_and_never_listens_to_the_window_scroll()
    {
        var code = WithoutComments(Js("js", "pages", "reader.js"));

        Assert.Contains("ged:read-progress", code);
        Assert.Contains(".ged-viewer__pages", code);
        Assert.DoesNotMatch(@"window\.addEventListener\(\s*[""']scroll", code);
        Assert.DoesNotMatch(@"\bonscroll\b", code);
        Assert.DoesNotMatch(@"[""']scroll[""']", code);
        Assert.DoesNotContain("scrollTop", code);
        Assert.DoesNotContain("pageYOffset", code);
        Assert.DoesNotContain("scrollY", code);
    }

    [Fact]
    public void The_reader_does_not_persist_the_immersive_choice_and_listens_for_F_and_Escape()
    {
        var code = WithoutComments(Js("js", "pages", "reader.js"));

        Assert.DoesNotContain("localStorage", code);
        Assert.DoesNotContain("sessionStorage", code);
        Assert.Contains("\"Escape\"", code);
        Assert.Contains("\"f\"", code);
        Assert.Contains("aria-pressed", code);
        // The shortcut never fires with a modifier (browser find), while the key is held, while typing, or over a modal or a menu.
        Assert.Contains("e.ctrlKey", code);
        Assert.Contains("e.repeat", code);
        Assert.Contains("typing()", code);
        Assert.Contains(".dropdown-menu.show", code);
    }

    [Fact]
    public void The_title_morph_is_named_only_during_a_transition_and_skips_reduced_motion()
    {
        var code = WithoutComments(Js("js", "shell", "morph.js"));
        var document = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css", "design", "document.css"));
        var shell = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css", "design", "shell.css"));

        Assert.Contains("pageswap", code);
        Assert.Contains("pagereveal", code);
        Assert.Contains("prefers-reduced-motion: reduce", code);
        Assert.Contains("transition.finished", code);
        // The name lives on a class the script adds and removes; it is never declared on a permanent selector.
        Assert.Matches(@"\.ged-vt-doc-title\s*\{\s*view-transition-name:\s*ged-doc-title;", document);
        Assert.Single(Regex.Matches(document, "view-transition-name:\\s*ged-doc-title"));
        // The names of the shell are untouched: still set only under the class of a running transition.
        Assert.Contains(".ged-vt-page .ged-sidebar { view-transition-name: ged-sidebar; }", shell);
        Assert.Contains(".ged-vt-page .ged-topbar { view-transition-name: ged-topbar; }", shell);
        Assert.Contains(".ged-vt-page .ged-content { view-transition-name: ged-content; }", shell);
    }

    [Fact]
    public void The_list_and_the_document_page_load_the_morph_script()
    {
        var views = Path.Combine(RepositoryPaths.AppProject, "Views", "Documents");

        Assert.Contains("~/js/shell/morph.js", File.ReadAllText(Path.Combine(views, "Index.cshtml")));
        Assert.Contains("~/js/shell/morph.js", File.ReadAllText(Path.Combine(views, "Details.cshtml")));
    }
}
