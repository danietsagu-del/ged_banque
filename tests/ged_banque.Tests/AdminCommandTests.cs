using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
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

/// <summary>
/// Plan item 1.2: the emergency command, run as a SEPARATE PROCESS against a real database. Its key ring is the
/// site's, so a link it issues must be accepted by the running site.
/// </summary>
public sealed class AdminCommandTests
{
    private const string AdminEmail = "admin@africagoldenbank.com";
    private const string Chosen = "Chosen#Pass7";

    private static Task<IsolatedHost> NewHostAsync() =>
        IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Seed:AdminEmail"] = AdminEmail });

    private static async Task<T> InScopeAsync<T>(IsolatedHost host, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private static Task<ApplicationUser> LoadAsync(IsolatedHost host, string email) => InScopeAsync(host, async sp =>
        await sp.GetRequiredService<ApplicationDbContext>().Users.AsNoTracking().SingleAsync(u => u.Email == email));

    private static string[] LogAndAuditFiles(IsolatedHost host) =>
        new[] { "logs", "audit-copy" }
            .Select(folder => Path.Combine(host.Root, folder))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.GetFiles(folder))
            .ToArray();

    private static string ReadSharedly(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static (string UserId, string Token) ParseLink(string output)
    {
        var url = output.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("https://ged.test/Account/SetPassword"));
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        return (query["userId"]!, query["token"]!);
    }

    /// <summary>Gives the seed administrator everything the command is meant to clear.</summary>
    private static Task PrepareAdministratorAsync(IsolatedHost host) => InScopeAsync(host, async sp =>
    {
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        var admin = (await users.FindByEmailAsync(AdminEmail))!;
        Assert.True((await users.AddPasswordAsync(admin, "Old#Password1")).Succeeded);
        await users.ResetAuthenticatorKeyAsync(admin);
        await users.SetTwoFactorEnabledAsync(admin, true);
        admin.EstActif = false;
        admin.MustChangePassword = false;
        await users.UpdateAsync(admin);
        await users.SetLockoutEndDateAsync(admin, DateTimeOffset.UtcNow.AddHours(1));
        return 0;
    });

    [Fact]
    public async Task The_printed_link_is_accepted_by_the_site_and_the_account_is_cleaned()
    {
        await using var host = await NewHostAsync();
        // The command runs in its own process with the system clock, so it dates the link in the machine's time zone; in production
        // the command and the site share the server and its zone. The site's test clock follows the machine here too: otherwise the
        // one-hour link looked expired on a machine several hours behind the production zone.
        host.Factory.Clock.SetLocalTimeZone(TimeZoneInfo.Local);
        _ = host.Factory.Server;
        await PrepareAdministratorAsync(host);
        var before = await LoadAsync(host, AdminEmail);

        var (exit, output, error) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminEmail, AdminCommandLine.PrintLinkFlag]);

        Assert.True(exit == AdminExitCode.Success, $"exit {exit}: {error} {output}");
        var (userId, token) = ParseLink(output);

        // The account: active, unlocked, no password, no authenticator, stamp changed, change forced.
        var after = await LoadAsync(host, AdminEmail);
        Assert.True(after.EstActif);
        Assert.Null(after.PasswordHash);
        Assert.False(after.TwoFactorEnabled);
        Assert.Null(after.LockoutEnd);
        Assert.True(after.MustChangePassword);
        Assert.NotEqual(before.SecurityStamp, after.SecurityStamp);
        Assert.Equal(userId, after.Id);

        // The running site (another process, same key ring) accepts the link: the token was issued by the command.
        var client = host.Factory.CreateAppClient();
        var first = await client.GetAsync($"/Account/SetPassword?userId={userId}&token={Uri.EscapeDataString(token)}");
        var page = WebUtility.HtmlDecode(await (await client.GetAsync(first.Headers.Location)).Content.ReadAsStringAsync());
        string Field(string name) => Regex.Match(page, $"name=\"{name}\"[^>]*value=\"([^\"]*)\"").Groups[1].Value;
        var post = await client.PostAsync("/Account/SetPassword", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["UserId"] = Field("UserId"), ["Token"] = Field("Token"),
            ["NouveauMotDePasse"] = Chosen, ["ConfirmationMotDePasse"] = Chosen,
            ["__RequestVerificationToken"] = Field("__RequestVerificationToken")
        }));
        Assert.Contains("/Account/Login", post.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(host.Factory.CreateAppClient(), AdminEmail, Chosen)).StatusCode);

        // The link never reaches a log or the audit copy.
        foreach (var file in LogAndAuditFiles(host))
        {
            var text = ReadSharedly(file);
            Assert.DoesNotContain(token, text);
            Assert.DoesNotContain(Uri.EscapeDataString(token), text);
        }
    }

    [Fact]
    public async Task The_use_is_audited_with_the_windows_user_and_the_owner_gets_an_email_without_the_link()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;

        var (exit, _, _) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminEmail, AdminCommandLine.PrintLinkFlag]);
        Assert.Equal(AdminExitCode.Success, exit);

        await InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var audit = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.TypeAction == TypeActionAudit.BreakGlassUsed);
            Assert.Contains(Environment.UserName, audit.Acteur, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(AdminEmail, audit.Details);

            var info = await db.CourrielsSortants.AsNoTracking().Where(c => c.Destinataire == AdminEmail).ToListAsync();
            var mail = Assert.Single(info);
            Assert.DoesNotContain("SetPassword", mail.Corps);
            Assert.DoesNotContain("token", mail.Corps);
            return 0;
        });
    }

    [Fact]
    public async Task Without_print_link_a_24_hour_link_is_sent_by_email_and_nothing_is_printed()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;

        var (exit, output, _) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminEmail]);

        Assert.Equal(AdminExitCode.Success, exit);
        Assert.DoesNotContain("SetPassword", output);
        var user = await LoadAsync(host, AdminEmail);
        Assert.Equal(TimeSpan.FromHours(24), user.SetupLinkExpiresAt - user.SetupLinkIssuedAt);
        var mail = await InScopeAsync(host, async sp =>
            await sp.GetRequiredService<ApplicationDbContext>().CourrielsSortants.AsNoTracking().SingleAsync(c => c.Destinataire == AdminEmail));
        Assert.Contains("/Account/SetPassword?userId=", mail.Corps);
        Assert.NotNull(mail.CorpsExpireLe);
    }

    [Fact]
    public async Task A_non_administrator_is_refused_without_the_flag_and_nothing_changes()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        var agentEmail = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, agentEmail, RoleNames.AgentBancaire);
        var before = await LoadAsync(host, agentEmail);

        var (exit, _, _) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, agentEmail, AdminCommandLine.PrintLinkFlag]);

        Assert.Equal(AdminExitCode.NotAnAdministrator, exit);
        var after = await LoadAsync(host, agentEmail);
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        Assert.Equal(before.SecurityStamp, after.SecurityStamp);
        Assert.False(await InScopeAsync(host, sp => sp.GetRequiredService<UserManager<ApplicationUser>>().IsInRoleAsync(after, RoleNames.AdministrateurIT)));
        Assert.False(await InScopeAsync(host, sp => sp.GetRequiredService<ApplicationDbContext>().AuditLogs
            .AnyAsync(a => a.TypeAction == TypeActionAudit.BreakGlassUsed)));
    }

    [Fact]
    public async Task The_restore_flag_gives_the_role_back_and_is_audited_separately()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        var agentEmail = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, agentEmail, RoleNames.AgentBancaire);

        var (exit, _, _) = await AdminProcess.RunAsync(host,
            [AdminCommandLine.ResetAdmin, agentEmail, AdminCommandLine.PrintLinkFlag, AdminCommandLine.RestoreAdminRoleFlag]);

        Assert.Equal(AdminExitCode.Success, exit);
        var user = await LoadAsync(host, agentEmail);
        Assert.True(await InScopeAsync(host, sp => sp.GetRequiredService<UserManager<ApplicationUser>>().IsInRoleAsync(user, RoleNames.AdministrateurIT)));
        Assert.True(await InScopeAsync(host, sp => sp.GetRequiredService<ApplicationDbContext>().AuditLogs
            .AnyAsync(a => a.TypeAction == TypeActionAudit.AccountUpdated && a.Details.Contains("restauré"))));
        Assert.True(await InScopeAsync(host, sp => sp.GetRequiredService<ApplicationDbContext>().AuditLogs
            .AnyAsync(a => a.TypeAction == TypeActionAudit.BreakGlassUsed)));
    }

    [Fact]
    public async Task An_unknown_account_and_missing_arguments_are_refused_with_distinct_exit_codes()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;

        Assert.Equal(AdminExitCode.AccountNotFound,
            (await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, "nobody@africagoldenbank.com"])).ExitCode);
        Assert.Equal(AdminExitCode.Usage, (await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin])).ExitCode);
        Assert.Equal(AdminExitCode.Usage,
            (await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminCommandLine.PrintLinkFlag])).ExitCode);
    }

    [Fact]
    public async Task A_missing_employe_is_recreated_in_the_configured_direction()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        await InScopeAsync(host, async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            db.Employes.RemoveRange(db.Employes.Where(e => e.Utilisateur.Email == AdminEmail));
            await db.SaveChangesAsync();
            return 0;
        });

        var (exit, _, _) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminEmail, AdminCommandLine.PrintLinkFlag]);

        Assert.Equal(AdminExitCode.Success, exit);
        var employe = await InScopeAsync(host, async sp => await sp.GetRequiredService<ApplicationDbContext>().Employes
            .AsNoTracking().Include(e => e.Direction).SingleAsync(e => e.Utilisateur.Email == AdminEmail));
        Assert.Equal("AUD", employe.Direction.Code);
    }

    [Fact]
    public async Task The_alert_goes_to_the_other_administrators_and_the_security_mailbox_directly_and_through_the_queue()
    {
        using var smtp = new FakeSmtpServer();
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        var otherAdmin = $"autre-admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, otherAdmin, RoleNames.AdministrateurIT);

        var (exit, _, error) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminEmail, AdminCommandLine.PrintLinkFlag],
            new Dictionary<string, string>
            {
                ["Email__Actif"] = "true", ["Email__Hote"] = "127.0.0.1", ["Email__Port"] = smtp.Port.ToString(),
                ["Security__AlertEmail"] = "securite@africagoldenbank.com"
            });

        Assert.True(exit == AdminExitCode.Success, error);

        // Directly over SMTP (one attempt), to the other administrator and the security mailbox, not to the target.
        List<(string Recipient, string Data)> direct;
        lock (smtp.Messages) direct = smtp.Messages.ToList();
        var cliLog = string.Join(Environment.NewLine, LogAndAuditFiles(host).Where(f => Path.GetFileName(f).StartsWith("admin-cli")).Select(ReadSharedly));
        Assert.True(direct.Any(m => m.Recipient == otherAdmin), "No direct message for the other administrator. CLI log: " + cliLog);
        Assert.Contains(direct, m => m.Recipient == "securite@africagoldenbank.com");
        Assert.DoesNotContain(direct, m => m.Recipient == AdminEmail);

        // And queued, for the site to send as well.
        await InScopeAsync(host, async sp =>
        {
            var queued = await sp.GetRequiredService<ApplicationDbContext>().CourrielsSortants.AsNoTracking()
                .Where(c => c.Sujet.Contains("ALERTE")).Select(c => c.Destinataire).ToListAsync();
            Assert.Contains(otherAdmin, queued);
            Assert.Contains("securite@africagoldenbank.com", queued);
            return 0;
        });

        // The warning event is written to the JSON log, and to the Windows Event Log when its source is installed.
        var logs = string.Join("\n", LogAndAuditFiles(host).Where(f => Path.GetFileName(f).StartsWith("admin-cli")).Select(ReadSharedly));
        Assert.Contains("BreakGlassUsed", logs);
    }

    /// <summary>
    /// Runs only where the Windows Event Log source "ged_banque" exists (it is created by scripts/install-eventlog.ps1): elsewhere
    /// (a CI runner, a developer machine without it) the test is reported as SKIPPED, with the reason, never as passed.
    /// </summary>
    public sealed class EventLogSourceFactAttribute : FactAttribute
    {
        public EventLogSourceFactAttribute()
        {
            if (!SourceInstalled())
                Skip = $"The Windows Event Log source '{AdminHost.EventLogSource}' is not installed on this machine, or cannot be checked " +
                       "without administrator rights (scripts/install-eventlog.ps1).";
        }

        // When the source is missing, SourceExists searches every event log, and a non-administrator may not read the Security log:
        // it throws instead of answering "no". That crashed the discovery of this test and of every test that reads the test
        // attributes (ActionCoverageTests) on a developer machine; a source that cannot be found is treated as not installed.
        private static bool SourceInstalled()
        {
            if (!OperatingSystem.IsWindows()) return false;
            try { return EventLog.SourceExists(AdminHost.EventLogSource); }
            catch (System.Security.SecurityException) { return false; }
        }
    }

    [EventLogSourceFact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task The_break_glass_warning_also_reaches_the_windows_event_log()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;

        var (exit, _, error) = await AdminProcess.RunAsync(host, [AdminCommandLine.ResetAdmin, AdminEmail, AdminCommandLine.PrintLinkFlag]);
        Assert.True(exit == AdminExitCode.Success, error);

        using var eventLog = new EventLog("Application");
        Assert.Contains(eventLog.Entries.Cast<EventLogEntry>().TakeLast(200),
            e => e.Source == AdminHost.EventLogSource && e.EntryType == EventLogEntryType.Warning && e.Message.Contains("BreakGlassUsed"));
    }

    [Fact]
    public async Task The_scan_command_removes_the_leaked_password_from_a_non_administrator()
    {
        await using var host = await NewHostAsync();
        _ = host.Factory.Server;
        var agentEmail = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, agentEmail, RoleNames.AgentBancaire);
        await InScopeAsync(host, async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var agent = (await users.FindByEmailAsync(agentEmail))!;
            agent.PasswordHash = users.PasswordHasher.HashPassword(agent, LeakedCredentials.AdminPassword);
            await users.UpdateAsync(agent);
            return 0;
        });

        var (exit, output, _) = await AdminProcess.RunAsync(host, [AdminCommandLine.ScanLeakedPasswords]);

        Assert.Equal(AdminExitCode.Success, exit);
        Assert.Contains("1 compte(s)", output);
        var agentAfter = await LoadAsync(host, agentEmail);
        Assert.Null(agentAfter.PasswordHash);
        Assert.True(agentAfter.MustChangePassword);
    }
}
