using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The real host, started in Production with the default (development) settings, must refuse to start.</summary>
public sealed class ProductionStartupTests
{
    [Fact]
    public void The_host_refuses_to_start_in_Production_with_an_incomplete_configuration()
    {
        using var factory = new ProductionFactory();

        var failure = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(failure);
        Assert.Contains("Invalid configuration, startup refused", Flatten(failure!));
    }

    private static string Flatten(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
            messages.Add(current.Message);
        return string.Join(" || ", messages);
    }

    private sealed class ProductionFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Journalisation:Dossier", Path.Combine(Path.GetTempPath(), "ged_banque_tests_logs_startup"));
            builder.UseSetting("Journalisation:EventLog", "false");
        }
    }
}
