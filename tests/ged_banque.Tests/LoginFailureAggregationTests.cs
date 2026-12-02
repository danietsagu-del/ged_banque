using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 1.pre, PR 2: anonymous sign-in failures are counted in memory and written as ONE inserted row per
/// address and window; an audit failure never blocks a sign-in. Each test owns its database and host.
/// </summary>
public sealed class LoginFailureAggregationTests
{
    private sealed class Environment : IAsyncDisposable
    {
        public string Database { get; private init; } = string.Empty;
        public string Storage { get; private init; } = string.Empty;
        public GedWebApplicationFactory Factory { get; private init; } = null!;

        public static async Task<Environment> CreateAsync(Action<IServiceCollection>? configureServices = null)
        {
            var database = await TestDatabase.CreateAsync();
            var storage = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(storage);
            return new Environment
            {
                Database = database,
                Storage = storage,
                Factory = new GedWebApplicationFactory(TestDatabase.ConnectionString(database), storage, null, configureServices)
            };
        }

        public async ValueTask DisposeAsync()
        {
            Factory.Dispose();
            await TestDatabase.DropAsync(Database);
            try { Directory.Delete(Storage, recursive: true); } catch (IOException) { }
        }
    }

    private static async Task FailUnknownSignInsAsync(HttpClient client, int count)
    {
        for (var i = 0; i < count; i++)
            await AccessByDefaultTests.PostLoginAsync(client, $"inconnu-{i}@africagoldenbank.com", "Mauvais-Mdp_1");
    }

    private static async Task<List<AuditLog>> AnonymousRowsAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.AuditLogs.AsNoTracking()
            .Where(a => a.TypeAction == TypeActionAudit.ConnexionEchouee && a.Acteur.StartsWith("Anonyme ("))
            .ToListAsync();
    }

    [Fact]
    public async Task A_hundred_unknown_account_failures_become_one_audit_row()
    {
        await using var env = await Environment.CreateAsync();
        var client = env.Factory.CreateAppClient();

        await FailUnknownSignInsAsync(client, 100);

        // Nothing is written per request.
        Assert.Empty(await AnonymousRowsAsync(env.Factory.Services));

        await env.Factory.Services.GetRequiredService<ILoginFailureAggregator>().FlushAsync();

        var row = Assert.Single(await AnonymousRowsAsync(env.Factory.Services));
        Assert.Contains("100 échec(s)", row.Details);
    }

    [Fact]
    public async Task The_window_end_writes_the_row_without_any_manual_flush()
    {
        await using var env = await Environment.CreateAsync();
        var client = env.Factory.CreateAppClient();
        await FailUnknownSignInsAsync(client, 4);

        // Moving the (fake) clock past the 5-minute window fires the timer of the hosted service.
        env.Factory.Clock.Advance(TimeSpan.FromMinutes(6));
        for (var wait = 0; wait < 50 && (await AnonymousRowsAsync(env.Factory.Services)).Count == 0; wait++)
            await Task.Delay(100);

        var row = Assert.Single(await AnonymousRowsAsync(env.Factory.Services));
        Assert.Contains("4 échec(s)", row.Details);
    }

    [Fact]
    public async Task Stopping_the_host_inserts_the_window_in_progress()
    {
        await using var env = await Environment.CreateAsync();
        var client = env.Factory.CreateAppClient();
        await FailUnknownSignInsAsync(client, 3);
        Assert.Empty(await AnonymousRowsAsync(env.Factory.Services));

        env.Factory.Dispose(); // stops the host: the hosted service flushes in StopAsync

        var details = new List<string>();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString(env.Database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT [Details] FROM [AuditLogs] WHERE [Acteur] LIKE N'Anonyme (%'";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) details.Add(reader.GetString(0));

        // On failure the message carries what the application logged, so that a rare failure explains itself.
        var logs = string.Join(" | ", env.Factory.LogEntries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message));
        Assert.True(details.Count == 1 && details[0].Contains("3 échec(s)"), $"rows: [{string.Join(" ; ", details)}] logs: {logs}");
    }

    [Fact]
    public async Task A_transient_failure_of_the_final_write_is_retried_and_the_count_is_kept()
    {
        var failures = new[] { 2 }; // the first two writes fail, as a database under load might
        await using var env = await Environment.CreateAsync(services =>
        {
            services.RemoveAll<IAuditService>();
            services.AddScoped<AuditService>();
            services.AddScoped<IAuditService>(sp => new FlakyAudit(sp.GetRequiredService<AuditService>(), failures));
        });
        var client = env.Factory.CreateAppClient();
        await FailUnknownSignInsAsync(client, 3);

        env.Factory.Dispose();

        await using var connection = new SqlConnection(TestDatabase.ConnectionString(env.Database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM [AuditLogs] WHERE [Acteur] LIKE N'Anonyme (%' AND [Details] LIKE N'3 échec(s)%'";
        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
        Assert.Equal(0, failures[0]);
    }

    private sealed class FlakyAudit(IAuditService inner, int[] failuresLeft) : IAuditService
    {
        public Task JournaliserAsync(Employe? employe, TypeActionAudit type, string cible, string details = "",
            ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null) =>
            inner.JournaliserAsync(employe, type, cible, details, resultat, documentId);

        public Task JournaliserAsync(ApplicationUser? utilisateur, TypeActionAudit type, string cible, string details = "",
            ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null) =>
            inner.JournaliserAsync(utilisateur, type, cible, details, resultat, documentId);

        public Task JournaliserTentativeAsync(string acteurLibre, TypeActionAudit type, string details,
            ResultatAudit resultat = ResultatAudit.Echec)
        {
            if (failuresLeft[0] > 0 && type == TypeActionAudit.ConnexionEchouee && acteurLibre.StartsWith("Anonyme ("))
            {
                failuresLeft[0]--;
                throw new InvalidOperationException("simulated transient failure");
            }

            return inner.JournaliserTentativeAsync(acteurLibre, type, details, resultat);
        }
    }

    [Fact]
    public async Task With_UPDATE_and_DELETE_refused_on_the_audit_table_the_failures_still_work()
    {
        await using var env = await Environment.CreateAsync();
        var client = env.Factory.CreateAppClient();
        _ = env.Factory.Server; // start the host (migrations) before adding the trigger

        // Simulates DENY UPDATE, DELETE for the application login: any UPDATE or DELETE fails.
        await using (var connection = new SqlConnection(TestDatabase.ConnectionString(env.Database)))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TRIGGER [tr_AuditLogs_deny_update_delete] ON [AuditLogs] INSTEAD OF UPDATE, DELETE AS " +
                "THROW 50002, N'UPDATE and DELETE are denied on AuditLogs', 1;";
            await command.ExecuteNonQueryAsync();
        }

        var failure = await Record.ExceptionAsync(async () =>
        {
            await FailUnknownSignInsAsync(client, 100);
            await env.Factory.Services.GetRequiredService<ILoginFailureAggregator>().FlushAsync();
        });

        Assert.Null(failure);
        Assert.Single(await AnonymousRowsAsync(env.Factory.Services));
    }

    private sealed class FailingAuditService : IAuditService
    {
        public Task JournaliserAsync(Employe? employe, TypeActionAudit type, string cible, string details = "",
            ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null) => throw new InvalidOperationException("audit down");

        public Task JournaliserAsync(ApplicationUser? utilisateur, TypeActionAudit type, string cible, string details = "",
            ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null) => throw new InvalidOperationException("audit down");

        public Task JournaliserTentativeAsync(string acteurLibre, TypeActionAudit type, string details,
            ResultatAudit resultat = ResultatAudit.Echec) => throw new InvalidOperationException("audit down");
    }

    [Fact]
    public async Task An_audit_failure_never_blocks_a_sign_in()
    {
        await using var env = await Environment.CreateAsync(services =>
        {
            services.RemoveAll<IAuditService>();
            services.AddScoped<IAuditService, FailingAuditService>();
        });
        _ = env.Factory.Server;
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(env.Factory.Services, email, RoleNames.AdministrateurIT);
        var client = env.Factory.CreateAppClient();

        var login = await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);

        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.DoesNotContain("/Account/Login", login.Headers.Location?.OriginalString ?? string.Empty);
    }
}
