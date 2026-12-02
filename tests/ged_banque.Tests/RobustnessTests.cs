using System.Net;
using System.Text;
using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Robustness of what runs unattended: the anonymous CSP report endpoint is bounded on every side, the real-time antivirus is proven
/// again while the site runs (and its loss refuses uploads), and the audit tables are seen to be insert-only for the application.
/// </summary>
public sealed class RobustnessTests
{
    // ---- /csp-report ----

    private const string Report = """{"csp-report":{"document-uri":"https://ged.test/x","violated-directive":"script-src-elem","blocked-uri":"https://evil.example/x.js"}}""";

    private static Task<HttpContext> PostReportAsync(IsolatedHost host, string address, string body = Report) =>
        host.Factory.Server.SendAsync(context =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(address);
            context.Request.Method = "POST";
            context.Request.Path = "/csp-report";
            context.Request.ContentType = "application/csp-report";
            context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        });

    /// <summary>A body whose length is not declared (sent in chunks) and that counts what the server reads of it.</summary>
    private sealed class UndeclaredBody(long length) : Stream
    {
        public long Served { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Served; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, length - Served);
            Array.Fill(buffer, (byte)'x', offset, n);
            Served += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_report_body_without_a_declared_length_is_read_up_to_the_limit_only()
    {
        await using var host = await IsolatedHost.CreateAsync();
        var body = new UndeclaredBody(1024 * 1024);
        var context = await host.Factory.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = "/csp-report";
            c.Request.ContentType = "application/csp-report";
            c.Request.Body = body;
        });

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        Assert.InRange(body.Served, CspReportEndpoint.MaxBodyBytes + 1, CspReportEndpoint.MaxBodyBytes + 64 * 1024); // never the whole megabyte
        Assert.DoesNotContain(host.Factory.LogEntries, e => e.Message.StartsWith("CSP violation"));

        // A declared length past the limit is refused before a single byte is read.
        var declared = new UndeclaredBody(1024 * 1024);
        var refused = await host.Factory.Server.SendAsync(c =>
        {
            c.Request.Method = "POST";
            c.Request.Path = "/csp-report";
            c.Request.ContentType = "application/csp-report";
            c.Request.ContentLength = 1024 * 1024;
            c.Request.Body = declared;
        });
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, refused.Response.StatusCode);
        Assert.Equal(0, declared.Served);

        // Exactly at the limit: read and answered (a malformed report is ignored).
        Assert.Equal(CspReportEndpoint.MaxBodyBytes, (await CspReportEndpoint.ReadBoundedAsync(new UndeclaredBody(CspReportEndpoint.MaxBodyBytes), default))!.Length);
        Assert.Null(await CspReportEndpoint.ReadBoundedAsync(new UndeclaredBody(CspReportEndpoint.MaxBodyBytes + 1), default));
    }

    [Fact]
    public async Task One_address_sends_a_bounded_number_of_reports_a_minute_and_the_log_takes_a_bounded_number_of_lines()
    {
        await using var host = await IsolatedHost.CreateAsync();

        // One address: 20 reports a minute, the 21st is refused; another address is not affected.
        for (int i = 0; i < CspReportEndpoint.ReportsPerMinutePerAddress; i++)
            Assert.Equal(StatusCodes.Status204NoContent, (await PostReportAsync(host, "10.1.0.1")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, (await PostReportAsync(host, "10.1.0.1")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status204NoContent, (await PostReportAsync(host, "10.1.0.2")).Response.StatusCode);

        // Many addresses: every report is answered, but at most 60 lines a minute reach the log.
        for (int a = 3; a <= 5; a++)
            for (int i = 0; i < CspReportEndpoint.ReportsPerMinutePerAddress; i++)
                Assert.Equal(StatusCodes.Status204NoContent, (await PostReportAsync(host, $"10.1.0.{a}")).Response.StatusCode);
        int Violations() => host.Factory.LogEntries.Count(e => e.Message.StartsWith("CSP violation"));
        Assert.Equal(CspReportEndpoint.LoggedPerMinute, Violations());   // 81 accepted, 60 logged, 21 counted

        // The next minute: the address may send again, and the first line logged says how many were not.
        host.Factory.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(StatusCodes.Status204NoContent, (await PostReportAsync(host, "10.1.0.1")).Response.StatusCode);
        Assert.Contains(host.Factory.LogEntries, e => e.Message.StartsWith("21 CSP violation report(s) were not logged"));
        Assert.Equal(CspReportEndpoint.LoggedPerMinute + 1, Violations());
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("5")]
    [InlineData("\"texte\"")]
    [InlineData("{\"csp-report\":\"x\"}")]
    [InlineData("{\"csp-report\":[1]}")]
    [InlineData("[{\"type\":\"csp-violation\",\"body\":{}}]")]
    public async Task A_report_that_is_json_but_not_an_object_is_ignored_without_an_error(string body)
    {
        await using var host = await IsolatedHost.CreateAsync();
        var context = await PostReportAsync(host, "10.2.0.1", body);

        Assert.Equal(StatusCodes.Status204NoContent, context.Response.StatusCode);
        Assert.DoesNotContain(host.Factory.LogEntries, e => e.Level >= LogLevel.Error || e.Message.StartsWith("CSP violation"));
    }

    [Fact]
    public void The_counters_hold_a_bounded_number_of_addresses_a_minute()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var limits = new CspReportLimits(clock);
        for (int i = 0; i < CspReportEndpoint.MaxAddressesPerMinute; i++)
            Assert.True(limits.AcceptFrom("a" + i));
        Assert.False(limits.AcceptFrom("new"));   // a new address past the cap
        Assert.True(limits.AcceptFrom("a1"));     // a known address still counts as before

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limits.AcceptFrom("new"));    // a new minute starts afresh
    }

    // ---- The antivirus while the site runs ----

    /// <summary>A self-test scanner whose verdict the test decides, writing a harmless file (never the real EICAR string here).</summary>
    private sealed class ScriptedSelfTestScanner() : AntivirusSelfTestScanner(NullLoggerFactory.Instance)
    {
        public ScanVerdict Verdict { get; set; } = ScanVerdict.Threat;
        public override IAntivirusScanner Create() => new Fixed(Verdict);
        public override string? TestContent => "harmless";

        private sealed class Fixed(ScanVerdict verdict) : IAntivirusScanner
        {
            public bool IsEnabled => true;
            public Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default) => Task.FromResult(verdict);
        }
    }

    [Fact]
    public async Task A_protection_lost_while_the_site_runs_refuses_uploads_alerts_once_and_recovers()
    {
        var scripted = new ScriptedSelfTestScanner();
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["Security:AlertEmail"] = "securite@africagoldenbank.com" },
            services => { services.RemoveAll<AntivirusSelfTestScanner>(); services.AddSingleton<AntivirusSelfTestScanner>(scripted); });
        _ = host.Factory.Server;
        var service = host.Services.GetRequiredService<AntivirusSelfTestService>();
        var health = host.Services.GetRequiredService<AntivirusHealth>();

        // Working: nothing changes.
        await service.RunOnceAsync(default);
        Assert.False(health.IsFailed);

        // The test file is no longer blocked: failed, one anomaly and one alert, even after a second failing run.
        scripted.Verdict = ScanVerdict.Clean;
        await service.RunOnceAsync(default);
        await service.RunOnceAsync(default);
        Assert.True(health.IsFailed);
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AnomaliesLog WHERE TypeAnomalie = {(int)TypeAnomalie.AntivirusInactif}"));
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Destinataire = N'securite@africagoldenbank.com' AND Sujet = N'[GED] ALERTE : antivirus inactif'"));

        // Meanwhile the on-access scanner refuses every file, and the readiness says why.
        var scanner = new OnAccessAntivirusScanner(NullLogger<OnAccessAntivirusScanner>.Instance, (_, _) => Task.CompletedTask, health);
        Assert.Equal(ScanVerdict.Unavailable, await scanner.ScanAsync("x"));
        var ready = await host.Factory.CreateAppClient().GetAsync("/sante/pret");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Contains("antivirus", await ready.Content.ReadAsStringAsync());

        // Blocked again: back to normal, and the same scanner accepts a clean file again.
        scripted.Verdict = ScanVerdict.Threat;
        await service.RunOnceAsync(default);
        Assert.False(health.IsFailed);
        Assert.Equal(ScanVerdict.Clean, await scanner.ScanAsync("x"));
        Assert.DoesNotContain("antivirus", await (await host.Factory.CreateAppClient().GetAsync("/sante/pret")).Content.ReadAsStringAsync());

        // A new outage alerts again (once per outage, not once ever).
        scripted.Verdict = ScanVerdict.Unavailable;
        await service.RunOnceAsync(default);
        Assert.Equal(2, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AnomaliesLog WHERE TypeAnomalie = {(int)TypeAnomalie.AntivirusInactif}"));
    }

    [Fact]
    public async Task The_periodic_test_runs_only_for_the_on_access_engine_and_waits_one_interval()
    {
        var scripted = new ScriptedSelfTestScanner { Verdict = ScanVerdict.Clean };
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string>
            {
                ["Antivirus:Enabled"] = "true", ["Antivirus:Engine"] = "OnAccess", ["Antivirus:SelfTestAtStartup"] = "false",
                ["Antivirus:SelfTestIntervalMinutes"] = "5"
            },
            services => { services.RemoveAll<AntivirusSelfTestScanner>(); services.AddSingleton<AntivirusSelfTestScanner>(scripted); });
        _ = host.Factory.Server;
        var health = host.Services.GetRequiredService<AntivirusHealth>();

        Assert.False(health.IsFailed); // nothing before the first interval (the start-up test covers the start)
        for (int wait = 0; wait < 40 && !health.IsFailed; wait++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromMinutes(5));
            await Task.Delay(100);
        }
        Assert.True(health.IsFailed);

        // While it fails, the test comes back every 2 minutes (not every interval): uploads return soon after the antivirus.
        scripted.Verdict = ScanVerdict.Threat;
        await Task.Delay(500); // the service schedules its next test (on the fake clock) after recording the failure
        host.Factory.Clock.Advance(AntivirusSelfTestService.RetryInterval); // ONE retry interval (less than the 5-minute interval)
        for (int wait = 0; wait < 40 && health.IsFailed; wait++) await Task.Delay(100);
        Assert.False(health.IsFailed);
    }

    /// <summary>A mail queue that can be made to fail, in front of the real one.</summary>
    private sealed class FlakySwitch { public bool Fail { get; set; } }

    private sealed class FlakyQueue(FileCourriels inner, FlakySwitch flaky) : IFileCourriels
    {
        public Task<ged_banque.Models.CourrielSortant> EnfilerAsync(string destinataire, string sujet, string corps, Guid? notificationId = null,
            CancellationToken ct = default, DateTime? corpsExpireLe = null) => inner.EnfilerAsync(destinataire, sujet, corps, notificationId, ct, corpsExpireLe);

        public IReadOnlyList<ged_banque.Models.CourrielSortant> Stage(IEnumerable<string> recipients, string subject, string body, Guid? announcementId = null) =>
            flaky.Fail ? throw new InvalidOperationException("queue down") : inner.Stage(recipients, subject, body, announcementId);
    }

    [Fact]
    public async Task An_outage_that_could_not_be_recorded_is_recorded_at_the_next_failing_test_and_only_once()
    {
        var scripted = new ScriptedSelfTestScanner { Verdict = ScanVerdict.Clean };
        var flaky = new FlakySwitch { Fail = true };
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["Security:AlertEmail"] = "securite@africagoldenbank.com" },
            services =>
            {
                services.RemoveAll<AntivirusSelfTestScanner>(); services.AddSingleton<AntivirusSelfTestScanner>(scripted);
                services.AddSingleton(flaky);
                services.AddScoped<FileCourriels>();
                services.RemoveAll<IFileCourriels>(); services.AddScoped<IFileCourriels, FlakyQueue>();
            });
        _ = host.Factory.Server;
        var service = host.Services.GetRequiredService<AntivirusSelfTestService>();
        string anomalies = $"SELECT COUNT(*) FROM AnomaliesLog WHERE TypeAnomalie = {(int)TypeAnomalie.AntivirusInactif}";
        string alerts = "SELECT COUNT(*) FROM CourrielsSortants WHERE Destinataire = N'securite@africagoldenbank.com'";

        await service.RunOnceAsync(default);                       // the outage starts while the queue is down: nothing written
        Assert.Equal(0, await host.ScalarAsync<int>(anomalies));   // (the anomaly and the alert are written together, or not at all)
        Assert.Equal(0, await host.ScalarAsync<int>(alerts));

        flaky.Fail = false;
        await service.RunOnceAsync(default);                       // still failing: the report is tried again and succeeds
        await service.RunOnceAsync(default);                       // still failing: not a second time
        Assert.Equal(1, await host.ScalarAsync<int>(anomalies));
        Assert.Equal(1, await host.ScalarAsync<int>(alerts));
    }

    // ---- The audit tables are insert-only for the application ----

    [Fact]
    public async Task The_effective_permissions_of_the_connection_decide_whether_the_audit_can_be_rewritten()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        await host.ScalarAsync<int>("""
            CREATE USER ged_app_ok WITHOUT LOGIN; CREATE USER ged_app_open WITHOUT LOGIN;
            CREATE USER ged_app_update WITHOUT LOGIN; CREATE USER ged_app_delete WITHOUT LOGIN; CREATE USER ged_app_one_table WITHOUT LOGIN;
            ALTER ROLE db_datareader ADD MEMBER ged_app_ok; ALTER ROLE db_datawriter ADD MEMBER ged_app_ok;
            ALTER ROLE db_datareader ADD MEMBER ged_app_open; ALTER ROLE db_datawriter ADD MEMBER ged_app_open;
            ALTER ROLE db_datareader ADD MEMBER ged_app_update; ALTER ROLE db_datawriter ADD MEMBER ged_app_update;
            ALTER ROLE db_datareader ADD MEMBER ged_app_delete; ALTER ROLE db_datawriter ADD MEMBER ged_app_delete;
            ALTER ROLE db_datareader ADD MEMBER ged_app_one_table; ALTER ROLE db_datawriter ADD MEMBER ged_app_one_table;
            DENY UPDATE, DELETE ON OBJECT::dbo.AuditLogs TO ged_app_ok; DENY UPDATE, DELETE ON OBJECT::dbo.AnomaliesLog TO ged_app_ok;
            DENY UPDATE ON OBJECT::dbo.AuditLogs TO ged_app_update; DENY UPDATE ON OBJECT::dbo.AnomaliesLog TO ged_app_update;
            DENY DELETE ON OBJECT::dbo.AuditLogs TO ged_app_delete; DENY DELETE ON OBJECT::dbo.AnomaliesLog TO ged_app_delete;
            DENY UPDATE, DELETE ON OBJECT::dbo.AuditLogs TO ged_app_one_table;
            SELECT 1
            """);

        async Task<bool> CanRewriteAs(string? user)
        {
            await using var db = host.NewContext();
            await db.Database.OpenConnectionAsync();
            // EXECUTE AS must be a statement of its own batch (inside sp_executesql it would end with that batch); the name is a
            // constant of this test.
#pragma warning disable EF1003
            if (user != null) await db.Database.ExecuteSqlRawAsync("EXECUTE AS USER = '" + user + "';");
#pragma warning restore EF1003
            try { return await AuditWriteOnlyCheck.CanRewriteAuditAsync(db); }
            finally { if (user != null) await db.Database.ExecuteSqlRawAsync("REVERT;"); }
        }

        Assert.False(await CanRewriteAs("ged_app_ok"));           // the least-privilege script applied
        Assert.True(await CanRewriteAs("ged_app_open"));          // a plain reader/writer: the script was not applied
        Assert.True(await CanRewriteAs("ged_app_update"));        // DELETE left
        Assert.True(await CanRewriteAs("ged_app_delete"));        // UPDATE left
        Assert.True(await CanRewriteAs("ged_app_one_table"));     // AnomaliesLog left open
        Assert.True(await CanRewriteAs(null));                    // the owner of a test database
    }

    [Fact]
    public async Task The_readiness_and_the_supervision_page_report_an_audit_the_application_can_rewrite()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Audit:RequireWriteOnly"] = "true" });
        _ = host.Factory.Server; // the test database's owner may rewrite everything

        var ready = await host.Factory.CreateAppClient().GetAsync("/sante/pret");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Contains("audit", await ready.Content.ReadAsStringAsync());

        var admin = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, admin, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, admin, GedFixture.TestPassword);
        var page = WebUtility.HtmlDecode(await (await client.GetAsync("/Supervision")).Content.ReadAsStringAsync());
        Assert.Contains("Le journal d'audit n'est pas protégé en écriture seule", page);
        Assert.DoesNotContain("La protection antivirus en temps réel ne bloque plus", page);

        // Off (Development, the test host): neither.
        await using var off = await IsolatedHost.CreateAsync();
        _ = off.Factory.Server;
        Assert.DoesNotContain("audit", await (await off.Factory.CreateAppClient().GetAsync("/sante/pret")).Content.ReadAsStringAsync());
    }
}
