using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.5: account creation and edition keep their invariants (no password, Q5, one transaction, admin set).</summary>
public sealed class UserIntegrityTests
{
    private const string Password = GedFixture.TestPassword;

    private static async Task<(string Email, string UserId, Guid EmployeId)> UserAsync(IsolatedHost host, string role, string direction = "AUD")
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var id = await GedFixture.CreateUserAsync(host.Services, email, role, direction);
        return (email, id, await Db(host, db => db.Employes.Where(e => e.UtilisateurId == id).Select(e => e.Id).SingleAsync()));
    }

    private static async Task<HttpClient> SignInAsync(IsolatedHost host, string email)
    {
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, Password)).StatusCode);
        return client;
    }

    private static async Task<T> Db<T>(IsolatedHost host, Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, Dictionary<string, string> form)
    {
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        form["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await client.PostAsync(url, new FormUrlEncodedContent(form));
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, string email, Guid direction, string role) =>
        PostAsync(client, "/User/Create", new() { ["Nom"] = "Dupont", ["Prenom"] = "Jean", ["Email"] = email, ["DirectionId"] = direction.ToString(), ["Role"] = role });

    private static Task<Guid> DirectionAsync(IsolatedHost host, string code) =>
        Db(host, db => db.Directions.Where(d => d.Code == code).Select(d => d.Id).SingleAsync());

    private static bool IsRefused(HttpResponseMessage r) =>
        r.StatusCode == HttpStatusCode.Forbidden
        || (r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.Contains("AccessDenied"));

    [Fact]
    public async Task An_editor_manages_no_account_whatever_the_form_says()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var editor = await UserAsync(host, RoleNames.Editeur, "AUD");
        var agent = await UserAsync(host, RoleNames.AgentBancaire, "AUD"); // an agent of the editor's own direction
        var client = await SignInAsync(host, editor.Email);
        var email = $"new-{Guid.NewGuid():N}@africagoldenbank.com";

        // Neither the list nor the creation form: refused.
        Assert.True(IsRefused(await client.GetAsync("/User")));
        Assert.True(IsRefused(await client.GetAsync("/User/Create")));

        // A forged creation (role Administrateur, another direction) creates nothing.
        Assert.True(IsRefused(await CreateAsync(client, email, await DirectionAsync(host, "JUR"), RoleNames.AdministrateurIT)));
        Assert.False(await Db(host, db => db.Users.AnyAsync(u => u.Email == email)));

        // Nor can the editor act on an agent of their own direction (they could before).
        foreach (var action in new[] { "SendSetupLink", "Unlock", "Deactivate", "Reactivate" })
            Assert.True(IsRefused(await PostAsync(client, $"/User/{action}", new() { ["employeId"] = agent.EmployeId.ToString() })), action);
        var after = await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == agent.UserId));
        Assert.True(after.EstActif);
        Assert.Null(after.SetupLinkTokenHash);
    }

    [Fact]
    public async Task An_administrator_creates_an_account_with_no_password_a_forced_change_and_the_author_recorded()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT, "AUD");
        var client = await SignInAsync(host, admin.Email);
        var email = $"new-{Guid.NewGuid():N}@africagoldenbank.com";

        Assert.Equal(HttpStatusCode.Redirect, (await CreateAsync(client, email, await DirectionAsync(host, "JUR"), RoleNames.Editeur)).StatusCode);

        var created = await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Email == email));
        Assert.Null(created.PasswordHash);
        Assert.True(created.MustChangePassword);
        using var scope = host.Services.CreateScope();
        Assert.Equal([RoleNames.Editeur], await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().GetRolesAsync(created));
        var employe = await Db(host, db => db.Employes.AsNoTracking().Include(e => e.Direction).SingleAsync(e => e.UtilisateurId == created.Id));
        Assert.Equal("JUR", employe.Direction.Code); // the administrator chooses the direction
        Assert.Equal(admin.EmployeId, employe.CreeParEmployeId);
        Assert.True(await Db(host, db => db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.AccountCreated && a.Cible == email)));
    }

    [Fact]
    public async Task An_existing_address_gives_the_administrator_the_precise_message_and_an_editor_is_refused()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var editor = await UserAsync(host, RoleNames.Editeur);
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var existing = await UserAsync(host, RoleNames.AgentBancaire);
        var aud = await DirectionAsync(host, "AUD");

        Assert.True(IsRefused(await CreateAsync(await SignInAsync(host, editor.Email), existing.Email, aud, RoleNames.AgentBancaire)));
        var asAdmin = WebUtility.HtmlDecode(await (await CreateAsync(await SignInAsync(host, admin.Email), existing.Email, aud, RoleNames.AgentBancaire)).Content.ReadAsStringAsync());

        Assert.Contains("déjà utilisée", asAdmin);
    }

    [Fact]
    public async Task The_allowed_domains_come_from_the_configuration()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Account:AllowedEmailDomains:0"] = "banque-test.cm" });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = await SignInAsync(host, admin.Email);
        var aud = await DirectionAsync(host, "AUD");

        await CreateAsync(client, "refused@elsewhere.com", aud, RoleNames.AgentBancaire);
        await CreateAsync(client, "accepted@banque-test.cm", aud, RoleNames.AgentBancaire);

        Assert.False(await Db(host, db => db.Users.AnyAsync(u => u.Email == "refused@elsewhere.com")));
        Assert.True(await Db(host, db => db.Users.AnyAsync(u => u.Email == "accepted@banque-test.cm")));
    }

    [Fact]
    public async Task Twenty_parallel_creations_get_unique_matricules()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var aud = await DirectionAsync(host, "AUD");
        var clients = new List<HttpClient>();
        for (var i = 0; i < 20; i++) clients.Add(await SignInAsync(host, admin.Email));

        await Task.WhenAll(clients.Select((c, i) => CreateAsync(c, $"par{i}-{Guid.NewGuid():N}@africagoldenbank.com", aud, RoleNames.AgentBancaire)));

        var matricules = await Db(host, db => db.Employes.AsNoTracking().Where(e => e.Matricule.StartsWith("EMP-")).Select(e => e.Matricule).ToListAsync());
        Assert.Equal(20, matricules.Count);
        Assert.Equal(matricules.Count, matricules.Distinct().Count());
    }

    [Fact]
    public async Task A_failure_in_the_middle_of_a_creation_leaves_no_account_behind()
    {
        await using var host = await IsolatedHost.CreateAsync(configureServices: services =>
        {
            services.RemoveAll<IGenerateurMatricule>();
            services.AddScoped<IGenerateurMatricule, FailingMatricule>();
        });
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var client = await SignInAsync(host, admin.Email);
        var email = $"rollback-{Guid.NewGuid():N}@africagoldenbank.com";

        var response = await CreateAsync(client, email, await DirectionAsync(host, "AUD"), RoleNames.AgentBancaire);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.False(await Db(host, db => db.Users.AnyAsync(u => u.Email == email)));
    }

    private sealed class FailingMatricule : IGenerateurMatricule
    {
        public Task<string> GenererAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("forced");
    }

    [Fact]
    public async Task Editing_an_account_refreshes_the_stamp_cancels_links_and_warns_the_old_address()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire, "AUD");
        var client = await SignInAsync(host, admin.Email);
        var before = await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == agent.UserId));
        var newEmail = $"moved-{Guid.NewGuid():N}@africagoldenbank.com";

        // Plant a link in flight.
        await Db(host, async db => { (await db.Users.SingleAsync(u => u.Id == agent.UserId)).SetupLinkTokenHash = new string('a', 64); await db.SaveChangesAsync(); return 0; });

        await PostAsync(client, "/User/Edit", new()
        {
            ["EmployeId"] = agent.EmployeId.ToString(), ["Nom"] = "Nouveau", ["Prenom"] = "Nom", ["Email"] = newEmail,
            ["DirectionId"] = (await DirectionAsync(host, "JUR")).ToString(), ["Role"] = RoleNames.Editeur
        });

        var after = await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == agent.UserId));
        Assert.Equal(newEmail, after.Email);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.NotNull(after.EmailChangedAt);
        Assert.Null(after.SetupLinkTokenHash);
        Assert.True(await Db(host, db => db.CourrielsSortants.AnyAsync(c => c.Destinataire == agent.Email)));
        using var scope = host.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().IsInRoleAsync(after, RoleNames.Editeur));
    }

    [Fact]
    public async Task A_promotion_to_administrator_removes_the_old_password()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var admin = await UserAsync(host, RoleNames.AdministrateurIT);
        var agent = await UserAsync(host, RoleNames.AgentBancaire);
        var client = await SignInAsync(host, admin.Email);

        await PostAsync(client, "/User/Edit", new()
        {
            ["EmployeId"] = agent.EmployeId.ToString(), ["Nom"] = "N", ["Prenom"] = "P", ["Email"] = agent.Email,
            ["DirectionId"] = (await DirectionAsync(host, "AUD")).ToString(), ["Role"] = RoleNames.AdministrateurIT
        });

        var promoted = await Db(host, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == agent.UserId));
        Assert.Null(promoted.PasswordHash);
        Assert.True(promoted.MustChangePassword);
        Assert.Equal(HttpStatusCode.OK, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), agent.Email, Password)).StatusCode); // old password: refused
    }

    [Fact]
    public async Task Two_administrators_demoting_each_other_at_once_leave_one_usable()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var a = await UserAsync(host, RoleNames.AdministrateurIT);
        var b = await UserAsync(host, RoleNames.AdministrateurIT);
        var clientA = await SignInAsync(host, a.Email);
        var clientB = await SignInAsync(host, b.Email);
        var aud = (await DirectionAsync(host, "AUD")).ToString();

        Task<HttpResponseMessage> Demote(HttpClient c, (string Email, string UserId, Guid EmployeId) target) =>
            PostAsync(c, "/User/Edit", new() { ["EmployeId"] = target.EmployeId.ToString(), ["Nom"] = "N", ["Prenom"] = "P", ["Email"] = target.Email, ["DirectionId"] = aud, ["Role"] = RoleNames.AgentBancaire });
        await Task.WhenAll(Demote(clientA, b), Demote(clientB, a));

        using var scope = host.Services.CreateScope();
        var usable = await AdminSetGuard.UsableAdministrators(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>())
            .Where(u => u.Id == a.UserId || u.Id == b.UserId).CountAsync();
        Assert.Equal(1, usable);
    }
}
