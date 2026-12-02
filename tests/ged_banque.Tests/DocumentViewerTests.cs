using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The PDF viewer core (contract: the viewer partial, its hooks and events): the self-hosted pdf.js is the pinned one, the CSP lets
/// its worker run from the site only and never allows eval, the preview page of a PDF mounts the viewer, and the page's script gets
/// the bytes as plain bytes (a browser may divert an application/pdf answer to its own viewer).
/// </summary>
[Collection(GedCollection.Name)]
public sealed class DocumentViewerTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static readonly string PdfJs = Path.Combine(RepositoryPaths.AppProject, "wwwroot", "lib", "pdfjs");

    [Fact]
    public void The_vendored_pdf_js_is_the_pinned_one_byte_for_byte()
    {
        var version = File.ReadAllLines(Path.Combine(PdfJs, "VERSION"));
        Assert.StartsWith("pdfjs-dist 4.10.38", version[0]);
        foreach (var file in new[] { "pdf.min.mjs", "pdf.worker.min.mjs" })
        {
            string pinned = version.Single(l => l.StartsWith($"sha256 {file} ", StringComparison.Ordinal)).Split(' ')[2];
            string actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(PdfJs, file))));
            Assert.Equal(pinned, actual);
        }
        Assert.True(File.Exists(Path.Combine(PdfJs, "LICENSE")));
        Assert.Contains("ged_banque/wwwroot/lib/pdfjs/** -text", File.ReadAllText(Path.Combine(RepositoryPaths.Root, ".gitattributes")));
    }

    [Fact]
    public void The_policy_lets_the_worker_run_from_the_site_only_and_never_allows_eval()
    {
        string policy = SecurityHeadersMiddleware.BuildPolicy("n");
        Assert.Contains("worker-src 'self';", policy);
        Assert.DoesNotContain("unsafe-eval", policy);
        Assert.DoesNotContain("blob:", policy);

        string module = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "js", "viewer", "ged-viewer.mjs"));
        Assert.Contains("isEvalSupported: false", module);
    }

    [Theory]
    [InlineData("application/pdf", "empty", "application/octet-stream")]   // the page's own script
    [InlineData("application/pdf", "document", "application/pdf")]          // the address opened directly
    [InlineData("application/pdf", "iframe", "application/pdf")]            // the fallback frame
    [InlineData("application/pdf", null, "application/pdf")]                // a client that does not say
    [InlineData("application/pdf", "Empty", "application/pdf")]             // the value the browser sends, exactly
    [InlineData("image/png", "empty", "image/png")]                         // only a PDF is diverted by a browser
    public void A_pdf_fetched_by_a_script_is_served_as_plain_bytes(string type, string? destination, string served) =>
        Assert.Equal(served, ServedFile.DisplayedType(type, destination));

    private async Task<HttpClient> SignInAsync(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role, "AUD");
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private async Task UsePdfAsync(Guid versionId, string extension = ".pdf")
    {
        string root = fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var version = await db.Versions.Include(v => v.Document).SingleAsync(v => v.Id == versionId);
        version.CheminFichier = $"document/{version.Document.Reference}/viewer{extension}";
        var physical = Path.Combine(root, version.CheminFichier.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        await File.WriteAllBytesAsync(physical, "%PDF-1.4 viewer test"u8.ToArray());
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_preview_page_of_a_pdf_mounts_the_viewer_and_its_stream_answers_the_script_with_plain_bytes()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var agent = await SignInAsync(RoleNames.AgentBancaire);
        var versionId = data.Versions["D1"];
        await UsePdfAsync(versionId);

        var page = await (await agent.GetAsync($"/Documents/Previsualiser?versionId={versionId}")).Content.ReadAsStringAsync();
        Assert.Contains("data-ged-viewer", page);
        Assert.Contains($"data-version-id=\"{versionId}\"", page);
        Assert.Contains($"data-document-id=\"{data.Documents["D1"]}\"", page);
        Assert.Matches("<script type=\"module\" src=\"/js/viewer/ged-viewer\\.mjs\\?v=[^\"]+\"></script>", page);
        // Every file of the viewer with the hash of its own content: a release never mixes an old file with a new one.
        Assert.Matches("data-progress-module=\"/js/viewer/progress\\.mjs\\?v=[^\"]+\"", page);
        Assert.Matches("data-pdfjs-module=\"/lib/pdfjs/pdf\\.min\\.mjs\\?v=[^\"]+\"", page);
        Assert.Matches("data-pdfjs-worker=\"/lib/pdfjs/pdf\\.worker\\.min\\.mjs\\?v=[^\"]+\"", page);
        Assert.Matches("<noscript><iframe class=\"ged-viewer__fallback\" src=\"[^\"]*PrevisualiserFlux\\?versionId=" + versionId, page);
        Assert.Single(Regex.Matches(page, "<iframe")); // the frame only inside <noscript>

        string stream = $"/Documents/PrevisualiserFlux?versionId={versionId}";
        using (var byScript = new HttpRequestMessage(HttpMethod.Get, stream))
        {
            byScript.Headers.Add("Sec-Fetch-Dest", "empty");
            var response = await agent.SendAsync(byScript);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
            Assert.Null(response.Content.Headers.ContentDisposition);
        }

        var direct = await agent.GetAsync(stream);
        Assert.Equal("application/pdf", direct.Content.Headers.ContentType?.MediaType);
        Assert.Equal("inline", direct.Content.Headers.ContentDisposition?.DispositionType);
    }

    [Fact]
    public async Task The_preview_page_of_an_image_keeps_the_image_and_loads_no_viewer()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var agent = await SignInAsync(RoleNames.AgentBancaire);
        var versionId = data.Versions["D1"];
        await UsePdfAsync(versionId, ".png");

        var page = await (await agent.GetAsync($"/Documents/Previsualiser?versionId={versionId}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("data-ged-viewer", page);
        Assert.DoesNotContain("ged-viewer.mjs", page);
        Assert.Contains($"PrevisualiserFlux?versionId={versionId}", page);
    }

    [Fact]
    public async Task The_viewer_s_files_are_served_with_the_types_the_browser_needs()
    {
        var client = fixture.Factory.CreateAppClient();
        foreach (var (path, type) in new[]
                 {
                     ("/lib/pdfjs/pdf.min.mjs", "text/javascript"), ("/lib/pdfjs/pdf.worker.min.mjs", "text/javascript"),
                     ("/js/viewer/ged-viewer.mjs", "text/javascript"), ("/js/viewer/progress.mjs", "text/javascript"),
                     ("/lib/pdfjs/standard_fonts/FoxitSerif.pfb", "application/octet-stream"), ("/css/viewer/ged-viewer.css", "text/css")
                 })
        {
            var response = await client.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {(int)response.StatusCode}");
            Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
        }

        // Only the types the viewer needs were added: a file of an unknown type is still not served.
        Assert.NotEqual(HttpStatusCode.OK, (await client.GetAsync("/lib/pdfjs/VERSION")).StatusCode);
    }

    [Fact]
    public void The_viewer_css_uses_design_tokens_only()
    {
        string css = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css", "viewer", "ged-viewer.css"));
        Assert.DoesNotMatch("#[0-9a-fA-F]{3,8}\\b", css);                       // no hex colour: the dark theme works
        Assert.DoesNotMatch("rgba?\\(", css);
        foreach (var property in new[] { "--ged-viewer-height", "--ged-viewer-gap", "--ged-viewer-bg" })
            Assert.Contains(property, css);
    }

    /// <summary>Runs the Node tests of the viewer's pure functions (tests/js); skipped, with the reason, when Node is not installed.</summary>
    public sealed class NodeFactAttribute : FactAttribute
    {
        public NodeFactAttribute()
        {
            // On the CI runner Node must be there: never a silent skip.
            if (NodePath() is null && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
                Skip = "Node.js is not on the PATH: the JavaScript unit tests (tests/js) cannot run here.";
        }

        internal static string? NodePath() =>
            (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator)
                .Select(dir => Path.Combine(dir.Trim('"'), OperatingSystem.IsWindows() ? "node.exe" : "node"))
                .FirstOrDefault(File.Exists);
    }

    [NodeFact]
    public void The_javascript_unit_tests_of_the_viewer_pass()
    {
        var start = new ProcessStartInfo(NodeFactAttribute.NodePath() ?? throw new InvalidOperationException("Node.js is not on the PATH."),
            "--test tests/js/viewer/progress.test.mjs tests/js/upload/upload-checks.test.mjs")
        {
            WorkingDirectory = RepositoryPaths.Root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        using var node = Process.Start(start)!;
        var stdout = node.StandardOutput.ReadToEndAsync();
        var stderr = node.StandardError.ReadToEndAsync();
        bool finished = node.WaitForExit(60_000);
        if (!finished) node.Kill(entireProcessTree: true);
        Assert.True(finished, "node --test did not finish in 60 s");
        string output = stdout.Result + stderr.Result;
        Assert.True(node.ExitCode == 0, output);
        Assert.Matches(@"pass [1-9]\d*", output);   // tests ran (the exit code says none failed)
    }
}
