using System.Data.Common;
using System.Net;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.6: the error pages are in French, use a layout without any database query, and the template leftovers are gone.</summary>
public sealed class ErrorPageTests
{
    private sealed class CommandCounter : DbCommandInterceptor
    {
        public int Count;

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(ref Count);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Count);
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData("/Home/CodeStatut?code=404", "Référence introuvable")]
    [InlineData("/Home/CodeStatut?code=403", "Accès refusé")]
    [InlineData("/Home/Error", "Une erreur est survenue")]
    public async Task Error_pages_render_in_French_without_one_database_query(string path, string expected)
    {
        var counter = new CommandCounter();
        await using var host = await IsolatedHost.CreateAsync(configureServices: services => services.ConfigureDbContext<ged_banque.Data.ApplicationDbContext>(options => options.AddInterceptors(counter)));
        var client = host.Factory.CreateAppClient();
        _ = await client.GetAsync("/sante/vivant"); // start the host: its own startup queries are not counted
        var before = counter.Count;

        var response = await client.GetAsync(path);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()); // Razor encodes accents

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(expected, html);
        Assert.DoesNotContain("ged-sidebar", html); // not the application layout
        Assert.Equal(before, counter.Count);
        Assert.True(before > 0, "the interceptor must be seeing the host's own queries, or this test proves nothing");
    }

    // The status-code pages re-run the request with its ORIGINAL method: a POST that ends in an error is replayed as a POST
    // to the error page, which must never be refused for want of an anti-forgery token (it would hide the real error).
    [Theory]
    [InlineData("/Home/CodeStatut?code=404", "Référence introuvable")]
    [InlineData("/Home/Error", "Une erreur est survenue")]
    public async Task Error_pages_answer_a_POST_without_a_token_instead_of_a_session_expired_page(string path, string expected)
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();

        var response = await client.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(expected, html);
        Assert.DoesNotContain("Session expirée", html);
    }

    [Fact]
    public async Task A_POST_that_ends_in_413_shows_the_413_page_not_the_session_expired_one()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var client = host.Factory.CreateAppClient();
        var tooLarge = "{\"csp-report\":{\"blocked-uri\":\"" + new string('x', 20_000) + "\"}}";

        var response = await client.PostAsync("/csp-report", new StringContent(tooLarge, System.Text.Encoding.UTF8, "application/csp-report"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.DoesNotContain("Session expirée", WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public void The_template_leftovers_are_removed()
    {
        Assert.False(File.Exists(Path.Combine(RepositoryPaths.Root, "lg.html")));
        Assert.False(File.Exists(Path.Combine(RepositoryPaths.AppProject, "Views", "Shared", "_Layout.cshtml.css")));
        Assert.False(File.Exists(Path.Combine(RepositoryPaths.AppProject, "Views", "Home", "Privacy.cshtml")));
        Assert.DoesNotContain("Welcome", File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Views", "Shared", "Error.cshtml")));
    }
}
