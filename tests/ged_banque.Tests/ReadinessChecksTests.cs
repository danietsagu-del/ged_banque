using System.Net;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.5: each readiness check fails with its own name, and only internal callers see the answer.</summary>
public sealed class ReadinessChecksTests
{
    private static async Task<string> ReadyBodyAsync(IsolatedHost host, HttpStatusCode expected)
    {
        var response = await host.Factory.CreateAppClient().GetAsync("/sante/pret");
        Assert.Equal(expected, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task A_database_without_read_committed_snapshot_is_not_ready()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        await host.ScalarAsync<int>($"ALTER DATABASE [{host.Database}] SET READ_COMMITTED_SNAPSHOT OFF WITH ROLLBACK IMMEDIATE; SELECT 1");

        Assert.Contains("rcsi", await ReadyBodyAsync(host, HttpStatusCode.ServiceUnavailable));
    }

    [Fact]
    public async Task A_share_past_the_critical_threshold_is_not_ready()
    {
        // Thresholds at zero: any volume is "too full".
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string>
        {
            ["StockageFichiers:SeuilAlerteAvertissementPourcent"] = "0",
            ["StockageFichiers:SeuilAlerteCritiquePourcent"] = "0"
        });

        Assert.Contains("capacite", await ReadyBodyAsync(host, HttpStatusCode.ServiceUnavailable));
    }

    [Fact]
    public async Task A_stuck_unsent_email_makes_the_host_not_ready_only_when_email_is_active()
    {
        await using var active = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Email:Actif"] = "true", ["Email:Hote"] = "smtp.test" });
        _ = active.Factory.Server;
        await using (var db = active.NewContext())
        {
            db.CourrielsSortants.Add(new CourrielSortant { Destinataire = "a@b.c", Sujet = "s", Corps = "c", Statut = StatutCourriel.EnAttente });
            await db.SaveChangesAsync();
            // Three hours old by the application's clock (the machine's DateTime.Now is in the future of it east of the production zone).
            var threeHoursAgo = active.Factory.Clock.GetLocalNow().DateTime.AddHours(-3);
            await db.CourrielsSortants.ExecuteUpdateAsync(s => s.SetProperty(c => c.DateCreation, threeHoursAgo));
        }

        Assert.Contains("courriels", await ReadyBodyAsync(active, HttpStatusCode.ServiceUnavailable));

        await using var inactive = await IsolatedHost.CreateAsync();
        _ = inactive.Factory.Server;
        await using (var db = inactive.NewContext())
        {
            db.CourrielsSortants.Add(new CourrielSortant { Destinataire = "a@b.c", Sujet = "s", Corps = "c", Statut = StatutCourriel.EnAttente });
            await db.SaveChangesAsync();
            var threeHoursAgo = inactive.Factory.Clock.GetLocalNow().DateTime.AddHours(-3);
            await db.CourrielsSortants.ExecuteUpdateAsync(s => s.SetProperty(c => c.DateCreation, threeHoursAgo));
        }

        Assert.Equal("pret", await ReadyBodyAsync(inactive, HttpStatusCode.OK));
    }

    [Fact]
    public async Task Many_permanent_email_failures_make_the_host_not_ready()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Email:Actif"] = "true", ["Email:Hote"] = "smtp.test" });
        _ = host.Factory.Server;
        await using (var db = host.NewContext())
        {
            for (var i = 0; i < ReadinessChecks.EmailFailureThreshold; i++)
                db.CourrielsSortants.Add(new CourrielSortant { Destinataire = "a@b.c", Sujet = "s", Corps = "", Statut = StatutCourriel.Echec });
            await db.SaveChangesAsync();
        }

        Assert.Contains("courriels", await ReadyBodyAsync(host, HttpStatusCode.ServiceUnavailable));
    }

    [Fact]
    public async Task Readiness_does_not_exist_for_callers_outside_the_internal_networks_but_liveness_does()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string>
        {
            ["Security:AdminNetworkRestriction"] = "Enforced",
            ["Security:AdminAllowedNetworks:0"] = "10.99.0.0/16"
        });
        var client = host.Factory.CreateAppClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/sante/pret")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/sante/vivant")).StatusCode);
    }

    [Fact]
    public void Disk_measures_are_real_and_cached_for_five_minutes()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var disks = new DiskSpace(clock);
        var folder = Path.Combine(Path.GetTempPath(), "ged_disk_" + Guid.NewGuid().ToString("N"), "not", "yet", "created");

        var first = disks.Measure(folder); // a folder that does not exist yet is measured through its first existing parent

        Assert.NotNull(first);
        Assert.True(first!.Value.Total > first.Value.Free && first.Value.Free > 0);
        Assert.Equal(first, disks.Measure(folder));
        clock.Advance(DiskSpace.CacheDuration + TimeSpan.FromSeconds(1));
        Assert.NotNull(disks.Measure(folder));
    }
}
