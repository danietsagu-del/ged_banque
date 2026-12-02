using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Respawn;
using Respawn.Graph;
using Xunit;

namespace ged_banque.Tests.Infrastructure;

/// <summary>
/// One LocalDB database and one application host per test collection.
/// The host applies the real migrations and the real seed at startup.
/// </summary>
public sealed class GedFixture : IAsyncLifetime
{
    /// <summary>Test password. It is deliberately NOT the leaked seed password.</summary>
    public const string TestPassword = "Zx9!Test-Pass_2026";

    private string _databaseName = string.Empty;
    private string _storageRoot = string.Empty;

    /// <summary>Folder of the audit copy kept outside the database.</summary>
    public string AuditMirrorFolder { get; private set; } = string.Empty;

    /// <summary>The initial administrator the seed creates (without a password) in every test database.</summary>
    public const string SeedAdminEmail = "admin@africagoldenbank.com";

    public string ConnectionString { get; private set; } = string.Empty;

    public GedWebApplicationFactory Factory { get; private set; } = null!;

    public IServiceProvider Services => Factory.Services;

    public async Task InitializeAsync()
    {
        _databaseName = await TestDatabase.CreateAsync();
        ConnectionString = TestDatabase.ConnectionString(_databaseName);
        _storageRoot = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_storageRoot);

        AuditMirrorFolder = Path.Combine(_storageRoot, "audit-copy");
        Factory = new GedWebApplicationFactory(ConnectionString, _storageRoot,
            new Dictionary<string, string>
            {
                ["Audit:MirrorFolder"] = AuditMirrorFolder,
                ["Seed:AdminEmail"] = SeedAdminEmail,
                ["DataProtection:KeysPath"] = Path.Combine(_storageRoot, "keys")
            });

        // Forces the host to start now: migrations and seed run during startup.
        _ = Factory.Server;
    }

    public async Task DisposeAsync()
    {
        Factory.Dispose();
        await TestDatabase.DropAsync(_databaseName);

        try { Directory.Delete(_storageRoot, recursive: true); }
        catch (IOException) { /* best effort: the OS temp folder is cleaned up eventually */ }
    }

    /// <summary>
    /// Wipes every table except the migrations history, then runs the real seed again
    /// (directions, types and the initial admin are removed by the reset).
    /// </summary>
    public async Task ResetAsync()
    {
        await using (var connection = new SqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            var respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
            {
                DbAdapter = DbAdapter.SqlServer,
                TablesToIgnore = [new Table("__EFMigrationsHistory")]
            });
            await respawner.ResetAsync(connection);
        }

        using var scope = Services.CreateScope();
        await DbInitializer.InitialiserAsync(scope.ServiceProvider);
    }

    /// <summary>Creates an active user with an <see cref="Employe"/> in the given direction.</summary>
    public Task<string> CreateUserAsync(string email, string role, string directionCode = "AUD", string password = TestPassword) =>
        CreateUserAsync(Services, email, role, directionCode, password);

    public static async Task<string> CreateUserAsync(
        IServiceProvider services, string email, string role, string directionCode = "AUD", string password = TestPassword)
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var direction = await db.Directions.FirstAsync(d => d.Code == directionCode);
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, EstActif = true };

        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            throw new InvalidOperationException("Test user creation failed: " + string.Join(", ", created.Errors.Select(e => e.Code)));

        var inRole = await users.AddToRoleAsync(user, role);
        if (!inRole.Succeeded)
            throw new InvalidOperationException("Test role assignment failed: " + string.Join(", ", inRole.Errors.Select(e => e.Code)));

        db.Employes.Add(new Employe
        {
            Matricule = "TST-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            Nom = "Test",
            Prenom = role,
            UtilisateurId = user.Id,
            DirectionId = direction.Id
        });
        await db.SaveChangesAsync();
        return user.Id;
    }

    public Task<string> CreateAdminAsync(string email) => CreateUserAsync(email, RoleNames.AdministrateurIT);

    /// <summary>Logs in through the real /Account/Login page, with the anti-forgery token.</summary>
    public static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string password)
    {
        var page = await client.GetAsync("/Account/Login");
        page.EnsureSuccessStatusCode();
        var html = await page.Content.ReadAsStringAsync();

        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        if (!match.Success)
            throw new InvalidOperationException("Anti-forgery token not found on the login page.");

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["MotDePasse"] = password,
            ["__RequestVerificationToken"] = match.Groups[1].Value
        });
        return await client.PostAsync("/Account/Login", form);
    }
}
