using System.Net;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 0.3: with pending migrations and Database:ApplyMigrationsOnStartup=false, the seed and the startup
/// checks do not run, a Critical entry is logged, and the site answers 503 (never a page on an incomplete schema).
/// </summary>
public sealed class PendingMigrationsStartupTests
{
    [Fact]
    public async Task Pending_migrations_without_permission_to_apply_them_block_the_site()
    {
        var database = await TestDatabase.CreateAsync(); // empty: every migration is pending
        var storage = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storage);

        try
        {
            using var factory = new GedWebApplicationFactory(
                TestDatabase.ConnectionString(database), storage,
                new Dictionary<string, string> { ["Database:ApplyMigrationsOnStartup"] = "false" });
            var client = factory.CreateAppClient();

            var login = await client.GetAsync("/Account/Login");
            var anyPage = await client.GetAsync("/Documents");
            var health = await client.GetAsync("/sante/vivant");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, login.StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, anyPage.StatusCode);
            Assert.NotEqual(HttpStatusCode.ServiceUnavailable, health.StatusCode); // health endpoints are exempt (3.5)

            Assert.Contains(factory.LogEntries,
                e => e.Level == LogLevel.Critical && e.Message.Contains("pending migration", StringComparison.OrdinalIgnoreCase));

            // Neither the migrations nor the seed ran.
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ged_banque.Data.ApplicationDbContext>();
            Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await TestDatabase.DropAsync(database);
            try { Directory.Delete(storage, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Pending_migrations_are_applied_when_the_option_allows_it()
    {
        var database = await TestDatabase.CreateAsync();
        var storage = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(storage);

        try
        {
            using var factory = new GedWebApplicationFactory(TestDatabase.ConnectionString(database), storage);
            var client = factory.CreateAppClient();

            var login = await client.GetAsync("/Account/Login");

            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ged_banque.Data.ApplicationDbContext>();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
        finally
        {
            await TestDatabase.DropAsync(database);
            try { Directory.Delete(storage, recursive: true); } catch (IOException) { }
        }
    }
}
