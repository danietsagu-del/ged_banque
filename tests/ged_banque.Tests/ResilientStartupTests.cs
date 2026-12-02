using System.Net;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.1: an unreachable database never crashes the site, and a refused start leaves a trace in a file.</summary>
public sealed class ResilientStartupTests
{
    [Fact]
    public async Task An_unreachable_database_leaves_the_site_up_and_not_ready()
    {
        var storage = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storage);
        try
        {
            using var factory = new GedWebApplicationFactory(
                "Server=127.0.0.1,1;Database=ged_banque;Integrated Security=True;Encrypt=False;Connect Timeout=2;ConnectRetryCount=0", storage);
            var client = factory.CreateAppClient();

            var alive = await client.GetAsync("/sante/vivant");
            var ready = await client.GetAsync("/sante/pret");
            var page = await client.GetAsync("/Account/Login");

            Assert.Equal(HttpStatusCode.OK, alive.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
            Assert.Contains("base", await ready.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.ServiceUnavailable, page.StatusCode);
        }
        finally
        {
            try { Directory.Delete(storage, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void A_refused_start_writes_its_cause_to_the_startup_log_file()
    {
        var logs = Path.Combine(Path.GetTempPath(), "ged_banque_tests_logs_" + Guid.NewGuid().ToString("N"));
        try
        {
            using var factory = new ProductionFactory(logs);

            Assert.NotNull(Record.Exception(() => factory.CreateClient()));

            var file = Assert.Single(Directory.GetFiles(logs, "startup-*.json"));
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var text = new StreamReader(stream).ReadToEnd();
            Assert.Contains("Invalid configuration, startup refused", text);
            Assert.Contains("still holds the placeholder", text);
        }
        finally
        {
            try { Directory.Delete(logs, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class ProductionFactory(string logFolder) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Journalisation:Dossier", logFolder);
            builder.UseSetting("Journalisation:EventLog", "false");
        }
    }
}
