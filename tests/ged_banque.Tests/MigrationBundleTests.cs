using System.Diagnostics;
using ged_banque.Data;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 3.2: the migration bundle built by CI (the only way the schema changes in production) migrates an empty
/// database and a database left at an older migration. The bundle takes minutes to build, so these tests run only when
/// <c>GED_MIGRATION_BUNDLE</c> names the built efbundle.exe (the CI sets it after building the bundle; locally they are skipped).
/// </summary>
public sealed class MigrationBundleTests
{
    private const string OldSnapshot = "20260905165518_FileCourrielsSortants";

    private static string? BundlePath => Environment.GetEnvironmentVariable("GED_MIGRATION_BUNDLE") is { Length: > 0 } path && File.Exists(path) ? path : null;

    private static ApplicationDbContext NewContext(string database) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(TestDatabase.ConnectionString(database)).Options);

    private static async Task<(int ExitCode, string Output)> RunBundleAsync(string bundle, string database)
    {
        var start = new ProcessStartInfo(bundle) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add("--connection");
        start.ArgumentList.Add(TestDatabase.ConnectionString(database));

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    [Fact]
    public async Task The_bundle_migrates_an_empty_database_and_one_left_at_an_older_migration()
    {
        if (BundlePath is not { } bundle) return; // not built in this run

        var empty = await TestDatabase.CreateAsync();
        var old = await TestDatabase.CreateAsync();
        try
        {
            await using (var db = NewContext(old)) await db.Database.MigrateAsync(OldSnapshot);

            foreach (var name in new[] { empty, old })
            {
                var (exit, output) = await RunBundleAsync(bundle, name);
                Assert.True(exit == 0, output);

                await using var db = NewContext(name);
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                Assert.False(db.Database.HasPendingModelChanges());
            }
        }
        finally
        {
            await TestDatabase.DropAsync(empty);
            await TestDatabase.DropAsync(old);
        }
    }
}
