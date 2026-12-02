using ged_banque.Cli;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.9: the post-restore commands, run as a separate process against a real database.</summary>
public sealed class RestoreCommandTests
{
    private const string AdminEmail = "admin@africagoldenbank.com";
    private const string UserEmail = "agent@africagoldenbank.com";

    private static Task<IsolatedHost> NewHostAsync() =>
        IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Seed:AdminEmail"] = AdminEmail });

    private static async Task<T> InScopeAsync<T>(IsolatedHost host, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<ApplicationUser> LoadAsync(IsolatedHost host, string email) => InScopeAsync(host, async sp =>
        await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == email));

    // Administrator with a password, a second factor and a pending link; plus an ordinary active user with a password.
    private static Task PrepareAsync(IsolatedHost host) => InScopeAsync(host, async sp =>
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = (await users.FindByEmailAsync(AdminEmail))!;
        Assert.True((await users.AddPasswordAsync(admin, "Old#Password1")).Succeeded);
        await users.ResetAuthenticatorKeyAsync(admin);
        await users.SetTwoFactorEnabledAsync(admin, true);
        admin.EstActif = true;
        admin.SetupLinkTokenHash = "hash";
        admin.SetupLinkExpiresAt = DateTime.UtcNow.AddHours(5);
        await users.UpdateAsync(admin);

        var user = new ApplicationUser { UserName = UserEmail, Email = UserEmail, EstActif = true };
        Assert.True((await users.CreateAsync(user, "Agent#Pass12345")).Succeeded);
        return 0;
    });

    [Fact]
    public async Task Rotating_stamps_changes_every_stamp_and_clears_links()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await PrepareAsync(host);
        var before = await LoadAsync(host, UserEmail);

        var (exit, output, error) = await AdminProcess.RunAsync(host, [RestoreCommands.RotateStamps]);

        Assert.True(exit == AdminExitCode.Success, $"exit {exit}: {error} {output}");
        Assert.NotEqual(before.SecurityStamp, (await LoadAsync(host, UserEmail)).SecurityStamp);
        Assert.Null((await LoadAsync(host, AdminEmail)).SetupLinkTokenHash);
    }

    [Fact]
    public async Task Invalidating_administrator_credentials_leaves_other_accounts_alone()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await PrepareAsync(host);

        var (exit, output, error) = await AdminProcess.RunAsync(host, [RestoreCommands.InvalidateAdminCredentials]);

        Assert.True(exit == AdminExitCode.Success, $"exit {exit}: {error} {output}");
        var admin = await LoadAsync(host, AdminEmail);
        Assert.Null(admin.PasswordHash);
        Assert.False(admin.TwoFactorEnabled);
        Assert.True(admin.MustChangePassword);
        Assert.Null(admin.SetupLinkTokenHash);
        Assert.NotNull((await LoadAsync(host, UserEmail)).PasswordHash);
    }

    [Fact]
    public async Task A_gap_in_the_audit_copy_disables_non_administrators_and_fails()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await PrepareAsync(host);
        Directory.CreateDirectory(Path.Combine(host.Root, "audit-copy"));
        await InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            db.AuditLogs.Add(new AuditLog
            {
                DateHeure = DateTime.UtcNow, Acteur = "someone", TypeAction = TypeActionAudit.AccountCreated,
                Cible = "x", Details = "created before the restore point"
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var (exit, output, error) = await AdminProcess.RunAsync(host, [RestoreCommands.CheckAuditMirror]);

        Assert.True(exit == AdminExitCode.AuditGap, $"exit {exit}: {error} {output}");
        Assert.False((await LoadAsync(host, UserEmail)).EstActif);
        Assert.True((await LoadAsync(host, AdminEmail)).EstActif);
    }

    [Fact]
    public async Task The_audit_line_of_the_first_user_load_is_not_a_gap_in_the_audit_copy()
    {
        // The script and the command agree on who wrote that line.
        Assert.Contains($"N'{RestoreCommands.SqlLoadActor}'", await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.Root, "scripts", "load-users.sql")));

        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await PrepareAsync(host);
        Directory.CreateDirectory(Path.Combine(host.Root, "audit-copy"));
        await InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            db.AuditLogs.Add(new AuditLog
            {
                DateHeure = DateTime.UtcNow, Acteur = RestoreCommands.SqlLoadActor, TypeAction = TypeActionAudit.AccountCreated,
                Cible = "Chargement initial des utilisateurs", Details = "3 compte(s) créé(s) par scripts/load-users.sql"
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var (exit, output, error) = await AdminProcess.RunAsync(host, [RestoreCommands.CheckAuditMirror]);

        Assert.True(exit == AdminExitCode.Success, $"exit {exit}: {error} {output}");
        Assert.True((await LoadAsync(host, UserEmail)).EstActif); // nobody is disabled
    }

    [Fact]
    public async Task A_complete_audit_copy_passes_and_changes_nothing()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await PrepareAsync(host);
        Directory.CreateDirectory(Path.Combine(host.Root, "audit-copy"));

        var (exit, output, error) = await AdminProcess.RunAsync(host, [RestoreCommands.CheckAuditMirror]);

        Assert.True(exit == AdminExitCode.Success, $"exit {exit}: {error} {output}");
        Assert.True((await LoadAsync(host, UserEmail)).EstActif);
    }

    // ---- Plan 3.9: effects seen from the site, and the audit copy missing or truncated ----

    [Fact]
    public async Task After_the_restore_commands_no_old_password_no_old_session_and_no_old_link_works()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await PrepareAsync(host);
        var admin = host.Factory.CreateAppClient();
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await GedFixture.LoginAsync(admin, AdminEmail, "Old#Password1")).StatusCode); // works before
        var user = host.Factory.CreateAppClient();
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await GedFixture.LoginAsync(user, UserEmail, "Agent#Pass12345")).StatusCode);

        Assert.Equal(0, (await AdminProcess.RunAsync(host, [RestoreCommands.InvalidateAdminCredentials])).ExitCode);
        Assert.Equal(0, (await AdminProcess.RunAsync(host, [RestoreCommands.RotateStamps])).ExitCode);
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(2)); // past the stamp validation interval

        // Every session fell, administrator's and ordinary user's alike.
        foreach (var client in new[] { admin, user })
        {
            var response = await client.GetAsync("/Documents");
            Assert.True(response.StatusCode == System.Net.HttpStatusCode.Redirect && response.Headers.Location!.OriginalString.Contains("/Account/Login"));
        }

        // The administrator's old password no longer opens a session (it was removed), the other user's still does (only the stamp changed).
        var again = host.Factory.CreateAppClient();
        var refused = await GedFixture.LoginAsync(again, AdminEmail, "Old#Password1");
        Assert.True(refused.StatusCode == System.Net.HttpStatusCode.OK || !refused.Headers.Location!.OriginalString.Contains("Documents"), "the old administrator password must not sign in");
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), UserEmail, "Agent#Pass12345")).StatusCode);
    }

    [Fact]
    public async Task A_missing_audit_folder_or_a_truncated_file_fails_the_check_and_disables_ordinary_accounts()
    {
        foreach (var damage in new[] { "missing", "truncated" })
        {
            await using var host = await NewHostAsync();
            _ = host.Factory.Server;
            await PrepareAsync(host);
            await using (var db = host.NewContext())
            {
                db.AuditLogs.Add(new AuditLog { DateHeure = DateTime.UtcNow, Acteur = "someone", TypeAction = TypeActionAudit.AccountCreated, Cible = "x", Details = "d" });
                await db.SaveChangesAsync();
            }

            var folder = Path.Combine(host.Root, "audit-copy");
            if (damage == "truncated")
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "audit-20261109.json"), "{\"@t\":\"2026-11-09T08:00:00Z\",\"AuditId\":\"cut-in-hal"); // cut in the middle of a line
            }

            var (exit, output, error) = await AdminProcess.RunAsync(host, [RestoreCommands.CheckAuditMirror]);

            Assert.True(exit == AdminExitCode.AuditGap, $"{damage}: exit {exit}: {error} {output}");
            Assert.False((await LoadAsync(host, UserEmail)).EstActif);
            Assert.True((await LoadAsync(host, AdminEmail)).EstActif);
        }
    }
}
