using System.Text.RegularExpressions;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Notifications under volume: the queue is drained in bulk without duplicates, the centre is paged, old read ones are purged.</summary>
public sealed class NotificationRobustnessTests
{
    private static async Task<Guid> EmployeeIdAsync(IsolatedHost host, string email, string role)
    {
        var userId = await GedFixture.CreateUserAsync(host.Services, email, role);
        await using var db = host.NewContext();
        return await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync();
    }

    private static Notification NewNotification(Guid employeeId, string title, bool read, DateTime? readAt = null) => new()
    {
        DestinataireId = employeeId, Type = TypeNotification.DemandeAccesAcceptee, Titre = title, Message = "m",
        EstLue = read, DateLecture = readAt
    };

    private sealed class CountingEmail : IServiceEmail
    {
        public bool IsActive => true;
        public List<string> Sent { get; } = [];

        public Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(sujet);
            return Task.FromResult<string?>(null);
        }
    }

    [Fact]
    public async Task A_burst_of_queued_e_mails_is_drained_in_a_few_passes_and_each_leaves_exactly_once()
    {
        var fake = new CountingEmail();
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string>
        {
            ["BackgroundServices:EmailDispatchEnabled"] = "true",
            ["Email:IntervalleExpeditionSecondes"] = "1",
            ["Email:TailleLotExpedition"] = "50"
        }, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(fake);
        });
        _ = host.Factory.Server;

        // 300 messages queued at the same time from concurrent scopes.
        await Parallel.ForEachAsync(Enumerable.Range(0, 300), new ParallelOptions { MaxDegreeOfParallelism = 24 }, async (i, _) =>
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IFileCourriels>().EnfilerAsync("agent@africagoldenbank.com", $"burst-{i}", "body");
        });

        // ONE tick of the sender must be enough: a full batch is followed at once by the next one. (The old fixed batch of 5,
        // or 50 per tick without the drain loop, would leave most of the messages waiting here.) The wait is real time only.
        host.Factory.Clock.Advance(TimeSpan.FromSeconds(1));
        for (var wait = 0; wait < 100 && await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE [Statut] = 2") < 300; wait++)
            await Task.Delay(200);

        Assert.Equal(300, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE [Statut] = 2"));
        lock (fake.Sent)
        {
            Assert.Equal(300, fake.Sent.Count);
            Assert.Equal(300, fake.Sent.Distinct().Count()); // never twice
        }
    }

    [Fact]
    public async Task The_centre_shows_one_page_at_a_time_clamps_the_page_and_never_shows_someone_elses()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var mine = await EmployeeIdAsync(host, "reader@africagoldenbank.com", RoleNames.AgentBancaire);
        var other = await EmployeeIdAsync(host, "other@africagoldenbank.com", RoleNames.AgentBancaire);
        await using (var db = host.NewContext())
        {
            db.Notifications.AddRange(Enumerable.Range(0, 120).Select(i => NewNotification(mine, $"mine-{i:000}", read: i % 2 == 0, DateTime.UtcNow)));
            db.Notifications.Add(NewNotification(other, "SOMEONE-ELSES", read: false));
            await db.SaveChangesAsync();
        }

        var client = host.Factory.CreateAppClient();
        Assert.Equal(System.Net.HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, "reader@africagoldenbank.com", GedFixture.TestPassword)).StatusCode);

        var first = await (await client.GetAsync("/Notifications")).Content.ReadAsStringAsync();
        Assert.Contains("Page 1 / 3", first);
        Assert.Equal(50, Regex.Matches(first, "class=\"list-group-item").Count);
        Assert.DoesNotContain("SOMEONE-ELSES", first);

        var last = await (await client.GetAsync("/Notifications?page=3")).Content.ReadAsStringAsync();
        Assert.Equal(20, Regex.Matches(last, "class=\"list-group-item").Count);

        var beyond = await (await client.GetAsync("/Notifications?page=999")).Content.ReadAsStringAsync();
        Assert.Contains("Page 3 / 3", beyond);
        var negative = await (await client.GetAsync("/Notifications?page=-4")).Content.ReadAsStringAsync();
        Assert.Contains("Page 1 / 3", negative);
    }

    [Fact]
    public async Task The_purge_deletes_only_old_read_notifications_whose_e_mail_is_finished()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var employee = await EmployeeIdAsync(host, "purge@africagoldenbank.com", RoleNames.AgentBancaire);
        var cutoff = new DateTime(2026, 1, 1);

        await using (var db = host.NewContext())
        {
            var oldRead = NewNotification(employee, "old-read", true, cutoff.AddDays(-10));
            var recentRead = NewNotification(employee, "recent-read", true, cutoff.AddDays(10));
            var oldUnread = NewNotification(employee, "old-unread", false);
            var oldReadPending = NewNotification(employee, "old-read-pending-mail", true, cutoff.AddDays(-10));
            db.Notifications.AddRange(oldRead, recentRead, oldUnread, oldReadPending);
            await db.SaveChangesAsync();
            db.CourrielsSortants.AddRange(
                new CourrielSortant { Destinataire = "a@b.c", Sujet = "s1", NotificationId = oldRead.Id, Statut = StatutCourriel.Envoye },
                new CourrielSortant { Destinataire = "a@b.c", Sujet = "s2", NotificationId = oldReadPending.Id, Statut = StatutCourriel.EnAttente });
            await db.SaveChangesAsync();
        }

        int purged;
        await using (var db = host.NewContext()) purged = await NotificationRetention.PurgeAsync(db, cutoff);

        Assert.Equal(1, purged);
        await using var check = host.NewContext();
        var titles = await check.Notifications.AsNoTracking().Select(n => n.Titre).ToListAsync();
        Assert.DoesNotContain("old-read", titles);
        Assert.Contains("recent-read", titles);
        Assert.Contains("old-unread", titles);
        Assert.Contains("old-read-pending-mail", titles);
        Assert.Equal(["s2"], await check.CourrielsSortants.AsNoTracking().Select(c => c.Sujet).ToListAsync()); // the finished e-mail went with its notification
    }
}
