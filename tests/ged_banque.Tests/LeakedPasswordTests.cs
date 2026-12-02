using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.2: the leaked password is refused everywhere and removed from any account that holds it; the seed has no password.</summary>
[Collection(GedCollection.Name)]
public sealed class LeakedPasswordTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    /// <summary>Puts the leaked password directly in the hash column, bypassing every validator (as old data would be).</summary>
    private Task PlantLeakedHashAsync(string userId) => InScopeAsync(async sp =>
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId))!;
        user.PasswordHash = users.PasswordHasher.HashPassword(user, LeakedCredentials.AdminPassword);
        await users.UpdateAsync(user);
        return 0;
    });

    private Task<ApplicationUser> LoadAsync(string userId) => InScopeAsync(async sp =>
        await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Id == userId));

    // --- The seed ---------------------------------------------------------------------------------

    [Fact]
    public async Task The_seed_creates_the_initial_administrator_without_a_password_and_forces_a_change()
    {
        var admin = await InScopeAsync(async sp =>
            await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == GedFixture.SeedAdminEmail));

        Assert.Null(admin.PasswordHash);
        Assert.True(admin.MustChangePassword);
        Assert.True(await InScopeAsync(sp => sp.GetRequiredService<UserManager<ApplicationUser>>().IsInRoleAsync(admin, RoleNames.AdministrateurIT)));
        Assert.True(await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Employes.AnyAsync(e => e.UtilisateurId == admin.Id && e.Matricule == "ADM-0001")));

        // Nobody can sign in with it (the leaked value included).
        var client = fixture.Factory.CreateAppClient();
        foreach (var password in new[] { LeakedCredentials.AdminPassword, "", "n'importe-quoi" })
        {
            var response = await GedFixture.LoginAsync(client, GedFixture.SeedAdminEmail, password);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // the form again, no redirect
        }
    }

    [Fact]
    public async Task The_seed_never_modifies_an_existing_administrator()
    {
        var admin = await InScopeAsync(async sp =>
            await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == GedFixture.SeedAdminEmail));
        await InScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var tracked = (await users.FindByIdAsync(admin.Id))!;
            Assert.True((await users.AddPasswordAsync(tracked, "Chosen#Pass1")).Succeeded);
            tracked.MustChangePassword = false;
            await users.UpdateAsync(tracked);
            db.Employes.RemoveRange(db.Employes.Where(e => e.UtilisateurId == admin.Id));
            await db.SaveChangesAsync();
            return 0;
        });
        var before = await LoadAsync(admin.Id);

        await InScopeAsync(async sp => await DbInitializer.InitialiserAsync(sp));

        var after = await LoadAsync(admin.Id);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        Assert.False(after.MustChangePassword);
        Assert.Equal(before.SecurityStamp, after.SecurityStamp);
        Assert.False(await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Employes.AnyAsync(e => e.UtilisateurId == admin.Id)));
    }

    [Fact]
    public async Task An_address_already_used_by_another_account_creates_nothing_and_logs_critical()
    {
        // The administrator loses its role: no administrator exists, but the configured address is taken.
        await InScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = (await users.FindByEmailAsync(GedFixture.SeedAdminEmail))!;
            await users.RemoveFromRoleAsync(admin, RoleNames.AdministrateurIT);
            return 0;
        });
        var accountsBefore = await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Users.CountAsync());

        await InScopeAsync(async sp => await DbInitializer.InitialiserAsync(sp));

        Assert.Equal(accountsBefore, await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Users.CountAsync()));
        Assert.Empty(await InScopeAsync(sp => sp.GetRequiredService<UserManager<ApplicationUser>>().GetUsersInRoleAsync(RoleNames.AdministrateurIT)));
        Assert.Contains(fixture.Factory.LogEntries, e => e.Level == LogLevel.Critical && e.Message.Contains("Seed:AdminEmail"));
    }

    private sealed class OverridingProvider(IServiceProvider inner, params (Type Type, object Instance)[] overrides) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            overrides.FirstOrDefault(o => o.Type == serviceType).Instance ?? inner.GetService(serviceType);
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ged_banque";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private async Task RemoveEveryAdministratorAsync() => await InScopeAsync(async sp =>
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var db = sp.GetRequiredService<ApplicationDbContext>();
        foreach (var admin in await users.GetUsersInRoleAsync(RoleNames.AdministrateurIT))
        {
            db.Employes.RemoveRange(db.Employes.Where(e => e.UtilisateurId == admin.Id));
            await db.SaveChangesAsync();
            await users.DeleteAsync(admin);
        }

        return 0;
    });

    [Fact]
    public async Task In_production_a_database_without_administrator_and_without_seed_address_refuses_to_start()
    {
        await RemoveEveryAdministratorAsync();

        using var scope = fixture.Services.CreateScope();
        var production = new OverridingProvider(scope.ServiceProvider,
            (typeof(IHostEnvironment), new FakeEnvironment(Environments.Production)),
            (typeof(IOptions<SeedOptions>), Microsoft.Extensions.Options.Options.Create(new SeedOptions { AdminEmail = "" })));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => DbInitializer.InitialiserAsync(production));
        Assert.Contains("Seed:AdminEmail", failure.Message);

        // Outside production the same situation only warns.
        var development = new OverridingProvider(scope.ServiceProvider,
            (typeof(IHostEnvironment), new FakeEnvironment(Environments.Development)),
            (typeof(IOptions<SeedOptions>), Microsoft.Extensions.Options.Options.Create(new SeedOptions { AdminEmail = "" })));
        Assert.True(await DbInitializer.InitialiserAsync(development));
    }

    // --- The validator ----------------------------------------------------------------------------

    [Fact]
    public async Task The_leaked_password_is_refused_at_creation_at_change_and_at_reset()
    {
        var email = $"leak-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, RoleNames.AgentBancaire);

        await InScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();

            var created = await users.CreateAsync(new ApplicationUser { UserName = "x" + email, Email = "x" + email }, LeakedCredentials.AdminPassword);
            Assert.Contains(created.Errors, e => e.Code == LeakedPasswordValidator.ErrorCode);

            var user = (await users.FindByIdAsync(userId))!;
            var changed = await users.ChangePasswordAsync(user, GedFixture.TestPassword, LeakedCredentials.AdminPassword);
            Assert.Contains(changed.Errors, e => e.Code == LeakedPasswordValidator.ErrorCode);

            var token = await users.GeneratePasswordResetTokenAsync(user);
            var reset = await users.ResetPasswordAsync(user, token, LeakedCredentials.AdminPassword);
            Assert.Contains(reset.Errors, e => e.Code == LeakedPasswordValidator.ErrorCode);

            // A different password still works.
            Assert.True((await users.ResetPasswordAsync(user, token, "Another#Pass2")).Succeeded);
            return 0;
        });
    }

    // --- Neutralization ---------------------------------------------------------------------------

    [Fact]
    public async Task An_administrator_holding_the_leaked_hash_loses_the_password_at_start_but_the_site_keeps_starting()
    {
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, RoleNames.AdministrateurIT);
        await PlantLeakedHashAsync(userId);
        var stampBefore = (await LoadAsync(userId)).SecurityStamp;

        var ready = await InScopeAsync(async sp => await DbInitializer.InitialiserAsync(sp));

        Assert.True(ready); // the application keeps starting
        var after = await LoadAsync(userId);
        Assert.Null(after.PasswordHash);
        Assert.True(after.MustChangePassword);
        Assert.NotEqual(stampBefore, after.SecurityStamp); // open sessions fall
        Assert.True(await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().AnomaliesLog
            .AnyAsync(a => a.TypeAnomalie == TypeAnomalie.LeakedPasswordRemoved)));
        Assert.Contains(fixture.Factory.LogEntries, e => e.Level == LogLevel.Critical && e.Message.Contains(userId));

        // Signing in with the leaked value is impossible.
        var response = await GedFixture.LoginAsync(fixture.Factory.CreateAppClient(), email, LeakedCredentials.AdminPassword);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task The_startup_check_leaves_other_passwords_alone_and_the_full_scan_catches_a_non_administrator()
    {
        var agentEmail = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        var agent = await fixture.CreateUserAsync(agentEmail, RoleNames.AgentBancaire);
        var innocent = await fixture.CreateUserAsync($"ok-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AgentBancaire);
        await PlantLeakedHashAsync(agent);
        var innocentHash = (await LoadAsync(innocent)).PasswordHash;

        // The start-up check is for administrators only.
        Assert.Equal(0, await InScopeAsync(async sp => await sp.GetRequiredService<ILeakedPasswordScanner>().NeutralizeAdministratorsAsync()));
        Assert.NotNull((await LoadAsync(agent)).PasswordHash);

        // The one-off scan covers every account, in batches (a batch of 1 proves the paging).
        var neutralized = await InScopeAsync(async sp => await sp.GetRequiredService<ILeakedPasswordScanner>().NeutralizeAllAccountsAsync(batchSize: 1));

        Assert.Equal(1, neutralized);
        Assert.Null((await LoadAsync(agent)).PasswordHash);
        Assert.True((await LoadAsync(agent)).MustChangePassword);
        Assert.Equal(innocentHash, (await LoadAsync(innocent)).PasswordHash);
        Assert.False((await LoadAsync(innocent)).MustChangePassword);
    }
}
