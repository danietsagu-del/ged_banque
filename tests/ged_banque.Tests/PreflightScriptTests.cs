using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 0.7: the read-only preflight report detects every category it announces.</summary>
public sealed class PreflightScriptTests
{
    private const string BeforeUniqueEmail = "20261109001732_AddEmailBodyExpiry";

    private static string ScriptPath => Path.Combine(RepositoryPaths.Root, "scripts", "preflight.sql");

    [Fact]
    public async Task On_a_clean_database_every_category_reports_zero()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using (var db = NewContext(name)) await db.Database.MigrateAsync();

            var (summary, details) = await RunPreflightAsync(name);

            Assert.NotEmpty(summary);
            Assert.All(summary.Values, count => Assert.Equal(0, count));
            Assert.Empty(details);
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task Every_announced_category_is_detected()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using (var db = NewContext(name))
            {
                // The report is run on a copy BEFORE the unique-e-mail migration: duplicates can only exist at that point.
                await db.Database.MigrateAsync(BeforeUniqueEmail);
                await using var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name));
                await LegacyDataSeeder.SeedProblemsAsync(seed);
            }

            var (summary, details) = await RunPreflightAsync(name);

            Assert.Equal(1, summary["RESTRICTED_NO_DIRECTION"]);
            Assert.Equal(2, summary["USER_WITHOUT_EMPLOYE"]);        // the orphan and the admin without Employe
            Assert.Equal(1, summary["ADMIN_WITHOUT_EMPLOYE"]);
            Assert.Equal(1, summary["DUPLICATE_EMAIL"]);
            Assert.Equal(1, summary["NORMALIZED_EMAIL_MISMATCH"]);
            Assert.Equal(1, summary["EMAIL_OUTSIDE_ALLOWED_DOMAINS"]);
            Assert.Equal(1, summary["ACCEPTED_WITHOUT_DATES"]);
            Assert.Equal(1, summary["VERSION_PATH_OUTSIDE_SPACES"]);
            Assert.Equal(1, summary["ZIP_PATH_OUTSIDE_SPACES"]);
            Assert.Equal(1, summary["TEMP_PATH_OUTSIDE_SPACES"]);
            Assert.Equal(1, summary["REFERENCE_NOT_WHITELISTED"]);
            Assert.Equal(1, summary["AUDIT_TOO_LONG"]);
            Assert.Equal(2, summary["ARCHIVED_WITH_ZIP"]);           // mass-archived, and the stale one
            Assert.Equal(1, summary["ARCHIVED_WITHOUT_ZIP"]);
            Assert.Equal(1, summary["ARCHIVED_SINGLE_AFTER_MASS"]);
            Assert.Equal(1, summary["IMPORTED_DOCUMENTS"]);

            // The detail result set names the offending rows.
            Assert.Contains(details, d => d.Code == "REFERENCE_NOT_WHITELISTED" && d.Info.Contains("BAD REF/1"));
            Assert.Contains(details, d => d.Code == "EMAIL_OUTSIDE_ALLOWED_DOMAINS" && d.Info == "orphan@gmail.com");
            Assert.Contains(details, d => d.Code == "IMPORTED_DOCUMENTS" && d.Info.Contains("IMP-0001"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task The_report_changes_nothing()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync(BeforeUniqueEmail);
            await using (var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name)))
                await LegacyDataSeeder.SeedProblemsAsync(seed);
            var before = await FingerprintAsync(db);

            await RunPreflightAsync(name);

            Assert.Equal(before, await FingerprintAsync(db));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    private static async Task<string> FingerprintAsync(ApplicationDbContext db) =>
        string.Join("|",
            await db.Documents.CountAsync(), await db.Users.CountAsync(), await db.Employes.CountAsync(),
            await db.DemandesAcces.CountAsync(), await db.Versions.CountAsync(), await db.AuditLogs.CountAsync(),
            await db.ArchivesZip.CountAsync(), await db.EntreesArchiveZip.CountAsync());

    private static ApplicationDbContext NewContext(string databaseName) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(TestDatabase.ConnectionString(databaseName)).Options);

    private static async Task<(Dictionary<string, int> Summary, List<(string Code, string Id, string Info)> Details)>
        RunPreflightAsync(string databaseName)
    {
        var script = await File.ReadAllTextAsync(ScriptPath);

        await using var connection = new SqlConnection(TestDatabase.ConnectionString(databaseName));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = script;
        command.CommandTimeout = 120;
        await using var reader = await command.ExecuteReaderAsync();

        var summary = new Dictionary<string, int>();
        while (await reader.ReadAsync())
            summary[reader.GetString(reader.GetOrdinal("Code"))] = reader.GetInt32(reader.GetOrdinal("Count"));

        var details = new List<(string, string, string)>();
        Assert.True(await reader.NextResultAsync(), "the report must return a detail result set");
        while (await reader.ReadAsync())
            details.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? string.Empty : reader.GetString(2)));

        return (summary, details);
    }
}
