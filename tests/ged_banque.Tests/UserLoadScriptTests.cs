using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The first load of the bank's users by INSERT (scripts/load-users.sql): one default password for everybody, the role
/// AgentBancaire when none is given, the bank's matricule when given and the application's EMP-NNNN otherwise. The script
/// runs against a real database of the application, and the people it creates sign in like anyone else.
/// </summary>
public sealed class UserLoadScriptTests
{
    private const string DefaultPassword = "Defaut#Banque2026";
    private const string Domain = "@africagoldenbank.com";

    private static string HashOf(string password) => new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), password);

    private static string Lit(string? value) => value is null ? "NULL" : "N'" + value.Replace("'", "''") + "'";

    private static string Row(string last, string first, string email, string direction, string? role = null, string? matricule = null) =>
        $"({Lit(last)}, {Lit(first)}, {Lit(email)}, {Lit(direction)}, {Lit(role)}, {Lit(matricule)})";

    private static string SetSetting(string script, string name, string value)
    {
        var pattern = $@"(DECLARE @{name}\s+\w+(?:\(\w+\))?\s+=\s+)[^;]+;";
        Assert.Matches(pattern, script); // the script keeps the settings this test drives
        return Regex.Replace(script, pattern, m => m.Groups[1].Value + value + ";");
    }

    /// <summary>The script as the bank would run it: hash and rows filled in, @DryRun = 0 unless asked otherwise.</summary>
    private static string Script(string hash, IEnumerable<string> rows, bool dryRun = false, bool skipExisting = false)
    {
        var script = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "scripts", "load-users.sql"));
        script = SetSetting(script, "PasswordHash", $"N'{hash}'");
        script = SetSetting(script, "DryRun", dryRun ? "1" : "0");
        script = SetSetting(script, "SkipExisting", skipExisting ? "1" : "0");

        var data = rows.ToList();
        var replacement = data.Count == 0
            ? string.Empty
            : "INSERT INTO #Import (LastName, FirstName, Email, DirectionCode, RoleName, Matricule) VALUES" + Environment.NewLine
              + string.Join("," + Environment.NewLine, data) + ";";
        var filled = Regex.Replace(script, "-- BEGIN DATA.*?-- END DATA", _ => replacement, RegexOptions.Singleline);
        Assert.NotEqual(script, filled);
        return filled;
    }

    /// <summary>Runs a script and returns the rows of each result set it displayed plus the error it raised, if any.</summary>
    private static async Task<(List<List<string>> Sets, string? Error)> RunSetsAsync(IsolatedHost host, string script)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString(host.Database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = script;
        var sets = new List<List<string>>();
        try
        {
            await using var reader = await command.ExecuteReaderAsync();
            do
            {
                var rows = new List<string>();
                while (await reader.ReadAsync())
                    rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i)?.ToString())));
                sets.Add(rows);
            }
            while (await reader.NextResultAsync());
        }
        catch (SqlException ex)
        {
            // What the script displayed before refusing, to read a failure.
            return (sets, ex.Message + " :: " + string.Join(" || ", sets.SelectMany(r => r)));
        }

        return (sets, null);
    }

    /// <summary>Every row the script displayed, whatever the result set.</summary>
    private static async Task<(List<string> Rows, string? Error)> RunAsync(IsolatedHost host, string script)
    {
        var (sets, error) = await RunSetsAsync(host, script);
        return (sets.SelectMany(r => r).ToList(), error);
    }

    private static async Task<IsolatedHost> NewHostAsync()
    {
        var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server; // starts the application: roles and directions are created
        return host;
    }

    /// <summary>The PROBLEMS of the control script (its first result set: no row = sound).</summary>
    private static async Task<List<string>> CheckUsersAsync(IsolatedHost host) => (await CheckSetsAsync(host))[0];

    private static async Task<List<List<string>>> CheckSetsAsync(IsolatedHost host)
    {
        var (sets, error) = await RunSetsAsync(host, await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.Root, "scripts", "check-users.sql")));
        Assert.True(error is null, error);
        return sets;
    }

    private static string Email(string name) => name + Domain;

    [Fact]
    public async Task The_load_creates_accounts_roles_and_employees_with_the_same_default_password_and_the_numbering_continues()
    {
        await using var host = await NewHostAsync();
        // The application already numbered people up to EMP-0041.
        await GedFixture.CreateUserAsync(host.Services, Email("existing"), RoleNames.AgentBancaire);
        await host.ScalarAsync<int>("UPDATE Employes SET Matricule = N'EMP-0041'; SELECT @@ROWCOUNT");

        var script = Script(HashOf(DefaultPassword),
        [
            Row("Dupont", "Jean", Email("jean-pierre.dupont"), "AUD"),                                  // no role -> AgentBancaire, matricule generated
            Row("Martin", "Awa", Email("awa.martin"), "COMPTA", "Editeur", "BQ-00123"),           // the bank's matricule is kept
            Row("Ngono", "Paul", Email("paul.ngono"), "dch", "rh"),                              // codes and roles are matched whatever the case
            Row("Test", "Mixed", "  Mixed.Case@AfricaGoldenBank.com ", "AUD", "agentbancaire")   // the address is trimmed and lower-cased
        ]);

        var (rows, error) = await RunAsync(host, script);
        Assert.True(error is null, error);
        Assert.Equal(4, rows.Count);

        await using var db = host.NewContext();
        var loaded = await db.Employes.AsNoTracking().Include(e => e.Utilisateur).Include(e => e.Direction)
            .Where(e => e.Utilisateur.Email != Email("existing")).ToListAsync();
        Assert.Equal(4, loaded.Count);

        string RoleOf(Employe e) => host.ScalarAsync<string>(
            $"SELECT r.Name FROM AspNetUserRoles ur JOIN AspNetRoles r ON r.Id = ur.RoleId WHERE ur.UserId = N'{e.UtilisateurId}'").GetAwaiter().GetResult();

        var jean = loaded.Single(e => e.Utilisateur.Email == Email("jean-pierre.dupont"));
        Assert.Equal(("EMP-0042", "AUD", "AgentBancaire"), (jean.Matricule, jean.Direction.Code, RoleOf(jean)));
        var awa = loaded.Single(e => e.Utilisateur.Email == Email("awa.martin"));
        Assert.Equal(("BQ-00123", "COMPTA", "Editeur"), (awa.Matricule, awa.Direction.Code, RoleOf(awa)));
        var paul = loaded.Single(e => e.Utilisateur.Email == Email("paul.ngono"));
        Assert.Equal(("EMP-0043", "DCH", "RH"), (paul.Matricule, paul.Direction.Code, RoleOf(paul)));
        var mixed = loaded.Single(e => e.Utilisateur.Email == "mixed.case@africagoldenbank.com");
        Assert.Equal(("EMP-0044", "AgentBancaire"), (mixed.Matricule, RoleOf(mixed)));
        Assert.Equal(("Dupont", "Jean"), (jean.Nom, jean.Prenom));

        // Every account: active, e-mail confirmed, must change the password, normalised fields, a stamp, the SAME hash.
        var users = loaded.Select(e => e.Utilisateur).ToList();
        Assert.All(users, u =>
        {
            Assert.True(u.EstActif && u.EmailConfirmed && u.MustChangePassword && u.LockoutEnabled);
            Assert.Equal(u.Email!.ToUpperInvariant(), u.NormalizedEmail);
            Assert.Equal(u.Email, u.UserName);
            Assert.False(string.IsNullOrEmpty(u.SecurityStamp));
            Assert.False(string.IsNullOrEmpty(u.ConcurrencyStamp));
        });
        Assert.Single(users.Select(u => u.PasswordHash).Distinct());

        // Local time (West Central Africa, UTC+1), not UTC and not the database server's zone.
        var expected = DateTime.UtcNow.AddHours(1);
        Assert.All(loaded, e => Assert.InRange(e.DateCreation, expected.AddMinutes(-5), expected.AddMinutes(5)));

        // The default password stops opening the account after 7 days, and is remembered so it can never be chosen again.
        Assert.All(users, u =>
        {
            Assert.InRange(u.InitialPasswordExpiresAt!.Value, expected.AddDays(7).AddMinutes(-5), expected.AddDays(7).AddMinutes(5));
            Assert.Equal(u.PasswordHash, u.InitialPasswordHash);
        });

        // One audit line for the whole load.
        var audit = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.Cible == "Chargement initial des utilisateurs");
        Assert.Equal(TypeActionAudit.AccountCreated, audit.TypeAction);
        Assert.Contains("4 compte(s)", audit.Details);

        // The site goes on numbering after the load, without a clash.
        using (var scope = host.Services.CreateScope())
            Assert.Equal("EMP-0045", await scope.ServiceProvider.GetRequiredService<IGenerateurMatricule>().GenererAsync());

        Assert.Empty(await CheckUsersAsync(host));
    }

    [Fact]
    public async Task A_loaded_person_signs_in_with_the_default_password_must_change_it_and_then_uses_their_own()
    {
        await using var host = await NewHostAsync();
        var (_, error) = await RunAsync(host, Script(HashOf(DefaultPassword), [Row("Dupont", "Jean", Email("jean.dupont"), "AUD")]));
        Assert.True(error is null, error);

        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, Email("jean.dupont"), DefaultPassword)).StatusCode);

        // Before the change, every page leads to the change page.
        var blocked = await client.GetAsync("/espace/notes-de-service");
        Assert.Equal("/Account/ChangePassword", blocked.Headers.Location?.OriginalString);

        const string chosen = "Mon#Secret2026x";
        var page = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var change = await client.PostAsync("/Account/ChangePassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["MotDePasseActuel"] = DefaultPassword, ["NouveauMotDePasse"] = chosen, ["ConfirmationMotDePasse"] = chosen,
            ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, change.StatusCode);
        Assert.NotEqual("/Account/ChangePassword", change.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/espace/notes-de-service")).StatusCode);

        // The default password no longer opens the account; the chosen one does.
        var other = host.Factory.CreateAppClient();
        Assert.NotEqual(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(other, Email("jean.dupont"), DefaultPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), Email("jean.dupont"), chosen)).StatusCode);
    }

    [Fact]
    public async Task A_dry_run_lists_what_would_be_created_and_writes_nothing()
    {
        await using var host = await NewHostAsync();
        var accountsBefore = await host.ScalarAsync<int>("SELECT COUNT(*) FROM AspNetUsers");

        var (rows, error) = await RunAsync(host, Script(HashOf(DefaultPassword),
            [Row("Dupont", "Jean", Email("jean.dupont"), "AUD"), Row("Martin", "Awa", Email("awa.martin"), "COMPTA")], dryRun: true));

        Assert.True(error is null, error);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.Contains(Email("jean.dupont")) && r.Contains("EMP-"));
        Assert.Equal(accountsBefore, await host.ScalarAsync<int>("SELECT COUNT(*) FROM AspNetUsers"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM AuditLogs WHERE Cible = N'Chargement initial des utilisateurs'"));
    }

    [Fact]
    public async Task The_numbers_given_by_the_file_count_as_in_use_before_the_generated_ones()
    {
        await using var host = await NewHostAsync();

        var (_, error) = await RunAsync(host, Script(HashOf(DefaultPassword),
        [
            Row("A", "A", Email("a"), "AUD", null, "EMP-0100"),
            Row("B", "B", Email("b"), "AUD")
        ]));

        Assert.True(error is null, error);
        Assert.Equal("EMP-0101", await host.ScalarAsync<string>($"SELECT Matricule FROM Employes e JOIN AspNetUsers u ON u.Id = e.UtilisateurId WHERE u.Email = N'{Email("b")}'"));
    }

    [Fact]
    public async Task A_number_given_by_the_file_beyond_32_bits_does_not_break_the_numbering()
    {
        await using var host = await NewHostAsync();

        var (_, error) = await RunAsync(host, Script(HashOf(DefaultPassword),
        [
            Row("A", "A", Email("a"), "AUD", null, "EMP-2147483647"),
            Row("B", "B", Email("b"), "AUD")
        ]));

        Assert.True(error is null, error);
        Assert.Equal("EMP-2147483648", await host.ScalarAsync<string>($"SELECT Matricule FROM Employes e JOIN AspNetUsers u ON u.Id = e.UtilisateurId WHERE u.Email = N'{Email("b")}'"));
    }

    [Fact]
    public async Task Lines_whose_account_already_exists_are_skipped_when_asked_and_refused_otherwise()
    {
        await using var host = await NewHostAsync();
        await GedFixture.CreateUserAsync(host.Services, Email("existing"), RoleNames.AgentBancaire);
        var rows = new[] { Row("Old", "One", Email("existing"), "AUD"), Row("New", "One", Email("newcomer"), "AUD") };

        var (_, refused) = await RunAsync(host, Script(HashOf(DefaultPassword), rows));
        Assert.Contains("Chargement refusé", refused);
        Assert.Equal(0, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AspNetUsers WHERE Email = N'{Email("newcomer")}'"));

        var (listing, error) = await RunAsync(host, Script(HashOf(DefaultPassword), rows, skipExisting: true));
        Assert.True(error is null, error);
        Assert.Contains(listing, l => l.Contains(Email("existing")) && l.Contains("ignorée"));
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AspNetUsers WHERE Email = N'{Email("newcomer")}'"));
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AspNetUsers WHERE Email = N'{Email("existing")}'")); // untouched
    }

    [Fact]
    public async Task Every_refused_load_lists_the_problem_and_writes_nothing()
    {
        await using var host = await NewHostAsync();
        await GedFixture.CreateUserAsync(host.Services, Email("existing"), RoleNames.AgentBancaire);
        var existingMatricule = await host.ScalarAsync<string>("SELECT TOP 1 Matricule FROM Employes");
        var hash = HashOf(DefaultPassword);
        string Good(string name = "ok") => Row("Nom", "Prenom", Email(name), "AUD");

        var cases = new (string Description, string Hash, string[] Rows, string Expected)[]
        {
            ("hash left as the placeholder", "<HASH_A_RENSEIGNER>", [Good()], "Hash du mot de passe"),
            ("clear password instead of a hash", DefaultPassword, [Good()], "Hash du mot de passe"),
            ("no line", hash, [], "Aucune ligne à charger"),
            ("missing name", hash, [Row("", "Jean", Email("a"), "AUD")], "Nom ou prénom absent"),
            ("not an address", hash, [Row("N", "P", "pas-un-email", "AUD")], "Adresse e-mail invalide"),
            ("no dot in the domain", hash, [Row("N", "P", "a@banque", "AUD")], "Adresse e-mail invalide"),
            ("space in the address", hash, [Row("N", "P", "a b" + Domain, "AUD")], "Adresse e-mail invalide"),
            ("accent in the address", hash, [Row("N", "P", "é" + Domain, "AUD")], "Adresse e-mail invalide"),
            ("two at signs", hash, [Row("N", "P", "a@@africagoldenbank.com", "AUD")], "Adresse e-mail invalide"),
            ("leading dot", hash, [Row("N", "P", ".a" + Domain, "AUD")], "Adresse e-mail invalide"),
            ("domain not allowed", hash, [Row("N", "P", "x@gmail.com", "AUD")], "Domaine non autorisé : gmail.com"),
            ("address twice in the data", hash, [Good("dup"), Row("N", "P", "DUP" + Domain, "AUD")], "Adresse en double"),
            ("account already existing", hash, [Row("N", "P", Email("existing"), "AUD")], "Un compte existe déjà"),
            ("unknown direction", hash, [Row("N", "P", Email("a"), "ZZZ")], "Direction inconnue : ZZZ"),
            ("unknown role", hash, [Row("N", "P", Email("a"), "AUD", "Chef")], "Rôle inconnu : Chef"),
            ("administrator role", hash, [Row("N", "P", Email("a"), "AUD", "AdministrateurIT")], "Rôle non chargeable"),
            ("matricule twice in the data", hash, [Row("N", "P", Email("a"), "AUD", null, "BQ-1"), Row("N", "P", Email("b"), "AUD", null, "bq-1")], "Matricule en double"),
            ("matricule already used", hash, [Row("N", "P", Email("a"), "AUD", null, existingMatricule)], "Ce matricule existe déjà"),
            ("matricule with a space", hash, [Row("N", "P", Email("a"), "AUD", null, "BQ 12")], "Matricule invalide")
        };

        var accountsBefore = await host.ScalarAsync<int>("SELECT COUNT(*) FROM AspNetUsers");
        var employeesBefore = await host.ScalarAsync<int>("SELECT COUNT(*) FROM Employes");

        foreach (var (description, scriptHash, rows, expected) in cases)
        {
            var (displayed, error) = await RunAsync(host, Script(scriptHash, rows));

            Assert.True(error is not null && error.Contains("Chargement refusé"), $"'{description}' was not refused: {error}");
            Assert.True(displayed.Any(r => r.Contains(expected)), $"'{description}': expected '{expected}' in: {string.Join(" || ", displayed)}");
            Assert.Equal(accountsBefore, await host.ScalarAsync<int>("SELECT COUNT(*) FROM AspNetUsers"));
            Assert.Equal(employeesBefore, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Employes"));
        }

        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM AuditLogs WHERE Cible = N'Chargement initial des utilisateurs'"));
    }

    [Fact]
    public async Task A_refused_load_lists_every_problem_at_once_not_only_the_first()
    {
        await using var host = await NewHostAsync();

        var (displayed, error) = await RunAsync(host, Script(HashOf(DefaultPassword),
        [
            Row("A", "A", "pas-un-email", "AUD"),
            Row("B", "B", Email("b"), "ZZZ"),
            Row("C", "C", Email("c"), "AUD", "Chef"),
            Row("D", "D", Email("d"), "AUD")
        ]));

        Assert.Contains("3 problème(s)", error);
        Assert.Contains(displayed, r => r.StartsWith("1 | Adresse e-mail invalide"));
        Assert.Contains(displayed, r => r.StartsWith("2 | Direction inconnue"));
        Assert.Contains(displayed, r => r.StartsWith("3 | Rôle inconnu"));
        Assert.DoesNotContain(displayed, r => r.StartsWith("4 |")); // the sound line is not accused
    }

    [Fact]
    public async Task The_control_script_lists_the_accounts_still_on_the_default_password_apart_from_the_problems()
    {
        await using var host = await NewHostAsync();
        var (_, error) = await RunAsync(host, Script(HashOf(DefaultPassword),
            [Row("Dupont", "Jean", Email("jean.dupont"), "AUD"), Row("Martin", "Awa", Email("awa.martin"), "AUD")]));
        Assert.True(error is null, error);
        await host.ScalarAsync<int>($"UPDATE AspNetUsers SET InitialPasswordExpiresAt = DATEADD(DAY, -1, SYSDATETIME()) WHERE Email = N'{Email("awa.martin")}'; SELECT @@ROWCOUNT");

        var sets = await CheckSetsAsync(host);

        Assert.Empty(sets[0]);                                                   // nothing is a problem
        Assert.Equal(2, sets[1].Count);
        Assert.Contains(sets[1], r => r.StartsWith(Email("jean.dupont")) && r.Contains("valable jusqu'au"));
        Assert.Contains(sets[1], r => r.StartsWith(Email("awa.martin")) && r.Contains("expiré"));
    }

    [Fact]
    public async Task The_validity_of_the_default_password_must_be_between_1_and_365_days()
    {
        await using var host = await NewHostAsync();

        foreach (var days in new[] { "0", "366", "NULL" })
        {
            var script = SetSetting(Script(HashOf(DefaultPassword), [Row("A", "A", Email("a"), "AUD")]), "DefaultPasswordValidityDays", days);
            var (displayed, error) = await RunAsync(host, script);

            Assert.True(error is not null && error.Contains("Chargement refusé"), $"{days}: {error}");
            Assert.Contains(displayed, r => r.Contains("DefaultPasswordValidityDays"));
        }

        Assert.Equal(0, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AspNetUsers WHERE Email = N'{Email("a")}'"));
    }

    [Fact]
    public async Task The_control_script_returns_nothing_on_a_sound_database_and_one_row_per_damaged_account()
    {
        await using var host = await NewHostAsync();
        await GedFixture.CreateUserAsync(host.Services, Email("sound"), RoleNames.AgentBancaire);
        Assert.Empty(await CheckUsersAsync(host));

        // An account inserted by hand the wrong way: no employee, no role, wrong normalised fields, no stamp, a clear password.
        await host.ScalarAsync<int>(
            "INSERT INTO AspNetUsers (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, PasswordHash, SecurityStamp, ConcurrencyStamp," +
            " PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, EstActif, MustChangePassword, LockoutCount)" +
            " VALUES (N'broken', N'broken@africagoldenbank.com', N'wrong', N'broken@africagoldenbank.com', N'WRONG', 1, N'Motdepasse1!', N'', NULL, 0, 0, 1, 0, 1, 1, 0);" +
            " SELECT 1");

        var problems = await CheckUsersAsync(host);
        Assert.Contains(problems, p => p.StartsWith("Compte sans fiche employé"));
        Assert.Contains(problems, p => p.StartsWith("Compte sans rôle"));
        Assert.Contains(problems, p => p.StartsWith("Champs normalisés incohérents"));
        Assert.Contains(problems, p => p.StartsWith("Cachet de sécurité"));
        Assert.Contains(problems, p => p.StartsWith("Hash de mot de passe invalide"));
        Assert.All(problems, p => Assert.Contains("broken@africagoldenbank.com", p));
    }
}
