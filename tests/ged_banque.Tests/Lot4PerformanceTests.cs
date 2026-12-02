using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The layout state, the indexes of the queries run on every page, the audit date filters, the supervision sizes and the coherence report.</summary>
public sealed class Lot4PerformanceTests
{
    private static async Task<HttpClient> SignInAsync(IsolatedHost host, string role, string direction = "AUD")
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, role, direction);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await (await client.GetAsync(url)).Content.ReadAsStringAsync());

    [Fact]
    public async Task The_menu_follows_the_roles_of_the_database_not_the_ones_of_the_cookie()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        var before = await PageAsync(client, "/espace/notes-de-service");
        Assert.Contains("navGroupAdministration", before);
        Assert.Contains("Administrateur IT", before);

        // Demoted in the database: the cookie still says "administrator" until its stamp is checked, the menu must already say "agent".
        await host.ScalarAsync<int>(
            "DELETE FROM AspNetUserRoles WHERE UserId = (SELECT Id FROM AspNetUsers WHERE Email = N'" + email + "');" +
            " INSERT INTO AspNetUserRoles (UserId, RoleId) SELECT u.Id, r.Id FROM AspNetUsers u, AspNetRoles r WHERE u.Email = N'" + email + "' AND r.Name = N'AgentBancaire';" +
            " SELECT 1");

        var after = await PageAsync(client, "/espace/notes-de-service");
        Assert.DoesNotContain("navGroupAdministration", after);
        Assert.DoesNotContain("navGroupParametrage", after);
        Assert.Contains("Agent Bancaire", after);
    }

    [Fact]
    public async Task The_bell_and_the_decisions_are_never_stale_while_a_new_space_shows_at_once()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AgentBancaire, "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        Assert.DoesNotContain("badge-count", await PageAsync(client, "/espace/notes-de-service"));

        await host.ScalarAsync<int>(
            "INSERT INTO Notifications (Id, DestinataireId, Titre, Message, Type, EstLue, EmailEnvoye, DateCreation) " +
            "SELECT NEWID(), e.Id, N't', N'm', 0, 0, 0, SYSDATETIME() FROM Employes e JOIN AspNetUsers u ON u.Id = e.UtilisateurId WHERE u.Email = N'" + email + "'; SELECT 1");
        Assert.Contains("badge-count\">1<", await PageAsync(client, "/espace/notes-de-service")); // the very next page shows it

        await host.ScalarAsync<int>(
            "UPDATE n SET EstLue = 1, DateLecture = SYSDATETIME() FROM Notifications n JOIN Employes e ON e.Id = n.DestinataireId JOIN AspNetUsers u ON u.Id = e.UtilisateurId WHERE u.Email = N'" + email + "'; SELECT 1");
        Assert.DoesNotContain("badge-count", await PageAsync(client, "/espace/notes-de-service"));      // and so does the next one

        await host.ScalarAsync<int>(
            "INSERT INTO TypesDocument (Id, Nom, CodeReference, Slug, EstEspaceDedie, DateCreation, LibellePluriel, Description, LibelleCreation, Icone, ManagedByHumanResources) " +
            "VALUES (NEWID(), N'Contrats', N'CTR', N'contrats', 1, SYSDATETIME(), N'Contrats', N'x', N'Nouveau contrat', N'bi-folder', 0); SELECT 1");
        Assert.Contains("/espace/contrats", await PageAsync(client, "/espace/notes-de-service"));
    }

    [Fact]
    public async Task The_indexes_of_the_page_counters_the_audit_journal_and_the_mail_purge_exist()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;

        foreach (var (table, column) in new[] { ("AnomaliesLog", "EstResolue"), ("DemandesAcces", "Statut"), ("AuditLogs", "DateHeure"), ("CourrielsSortants", "CorpsExpireLe"),
                                                ("CourrielsSortants", "PublicationAnnouncementId") })
        {
            Assert.Equal(1, await host.ScalarAsync<int>(
                "SELECT COUNT(*) FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id " +
                "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                $"WHERE i.object_id = OBJECT_ID(N'{table}') AND c.name = N'{column}' AND ic.key_ordinal = 1 AND i.is_primary_key = 0"));
        }
    }

    [Fact]
    public async Task The_audit_date_filters_cover_the_whole_last_day_and_nothing_after_it()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await SignInAsync(host, RoleNames.AdministrateurIT);
        await host.ScalarAsync<int>(
            "INSERT INTO AuditLogs (Id, DateHeure, Acteur, TypeAction, Cible, Details, Resultat, DateCreation) VALUES " +
            "(NEWID(), '2026-03-09 23:59:59', N'a', 0, N'ligne-veille', N'd', 0, SYSDATETIME())," +
            "(NEWID(), '2026-03-10 00:00:00', N'a', 0, N'ligne-debut', N'd', 0, SYSDATETIME())," +
            "(NEWID(), '2026-03-10 23:59:59', N'a', 0, N'ligne-fin', N'd', 0, SYSDATETIME())," +
            "(NEWID(), '2026-03-11 00:00:00', N'a', 0, N'ligne-lendemain', N'd', 0, SYSDATETIME()); SELECT 1");

        var page = await PageAsync(admin, "/AuditLog?DateDebut=2026-03-10&DateFin=2026-03-10");

        Assert.Contains("ligne-debut", page);
        Assert.Contains("ligne-fin", page);          // 23:59:59 of the last day is in
        Assert.DoesNotContain("ligne-veille", page);
        Assert.DoesNotContain("ligne-lendemain", page); // midnight of the day after is out

        // "Du" alone means that day only.
        var from = await PageAsync(admin, "/AuditLog?DateDebut=2026-03-10");
        Assert.Contains("ligne-debut", from);
        Assert.Contains("ligne-fin", from);
        Assert.DoesNotContain("ligne-lendemain", from);
        Assert.DoesNotContain("ligne-veille", from);

        var range = await PageAsync(admin, "/AuditLog?DateDebut=2026-03-10&DateFin=2026-03-11");
        Assert.Contains("ligne-debut", range);
        Assert.Contains("ligne-lendemain", range);
        Assert.DoesNotContain("ligne-veille", range);
        var until = await PageAsync(admin, "/AuditLog?DateFin=2026-03-10");
        Assert.Contains("ligne-veille", until);
        Assert.DoesNotContain("ligne-lendemain", until);
    }

    [Fact]
    public async Task The_supervision_sizes_come_from_the_database_without_asking_the_share()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Controllers", "SupervisionController.cs"));
        var index = source[source.IndexOf("public async Task<IActionResult> Index(", StringComparison.Ordinal)..source.IndexOf("public async Task<IActionResult> Coherence(", StringComparison.Ordinal)];
        Assert.DoesNotContain("ObtenirTaille", index);
        Assert.DoesNotContain(".Existe(", index);

        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await SignInAsync(host, RoleNames.AdministrateurIT);
        var doc = await PublishedDocuments.CreateAsync(host, "Sized", "AUD");
        // 5 MiB recorded for the version, and NO file on the share: the page still reports the recorded size.
        await host.ScalarAsync<int>($"UPDATE Versions SET SizeBytes = 5242880 WHERE DocumentId = '{doc.DocumentId}'; SELECT 1");

        var page = await PageAsync(admin, "/Supervision");

        Assert.Contains("5 Mo", page);
    }

    [Fact]
    public async Task Turning_the_pages_of_the_coherence_inventory_reuses_it_and_a_new_visit_builds_it_again()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await SignInAsync(host, RoleNames.AdministrateurIT);
        var stray = Path.Combine(host.Root, "archive", "stray");
        Directory.CreateDirectory(stray);
        for (var i = 1; i <= 60; i++) await File.WriteAllTextAsync(Path.Combine(stray, $"a{i:D3}.pdf"), "x");

        var first = await PageAsync(admin, "/Supervision/Coherence");
        var id = Regex.Match(first, "Coherence\\?[^\"]*r=([0-9a-f-]{36})").Groups[1].Value;
        Assert.NotEmpty(id);                                       // the links of the pager carry the identifier of this inventory
        Assert.Contains("a001.pdf", first);

        // A file added after the first page: the next page of the SAME visit does not see it (it is not walked again) ...
        await File.WriteAllTextAsync(Path.Combine(stray, "z-late.pdf"), "x");
        var second = await PageAsync(admin, $"/Supervision/Coherence?pa=2&r={id}");
        Assert.DoesNotContain("z-late.pdf", second);
        Assert.Contains("a051.pdf", second);

        // ... a new visit does.
        var fresh = await PageAsync(admin, "/Supervision/Coherence?pa=2");
        Assert.Contains("z-late.pdf", fresh);

        // An unknown identifier is no error: the inventory is simply built again.
        Assert.Contains("z-late.pdf", await PageAsync(admin, $"/Supervision/Coherence?pa=2&r={Guid.NewGuid()}"));
    }
}
