using ged_banque.Data;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The e-mails of an announcement or an alert belong to no notification: once finished and old, they are deleted on their own.</summary>
public sealed class EmailRetentionTests
{
    private static string At(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss");

    [Fact]
    public async Task Only_old_finished_emails_without_a_notification_are_deleted()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var now = host.Factory.Clock.GetLocalNow().DateTime;
        var old = At(now.AddMonths(-13));
        var recent = At(now.AddMonths(-2));

        // Statut: 0 waiting, 1 being sent, 2 sent, 3 failed.
        await host.ScalarAsync<int>(
            "INSERT INTO CourrielsSortants (Id, Destinataire, Sujet, Corps, Statut, NombreTentatives, DateProchaineTentative, DateCreation) VALUES " +
            $"(NEWID(), N'a@x.com', N'old-sent', N'', 2, 1, '{old}', '{old}')," +
            $"(NEWID(), N'a@x.com', N'old-failed', N'', 3, 8, '{old}', '{old}')," +
            $"(NEWID(), N'a@x.com', N'recent-sent', N'', 2, 1, '{recent}', '{recent}')," +
            $"(NEWID(), N'a@x.com', N'old-waiting', N'b', 0, 0, '{old}', '{old}')," +
            $"(NEWID(), N'a@x.com', N'old-being-sent', N'b', 1, 0, '{old}', '{old}'); SELECT 1");

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purged = await EmailRetention.PurgeFinishedAsync(db, now.AddMonths(-12));

        Assert.Equal(2, purged);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Sujet IN (N'old-sent', N'old-failed')"));
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Sujet IN (N'recent-sent', N'old-waiting', N'old-being-sent')"));
    }

    [Fact]
    public async Task The_email_of_a_notification_is_left_to_the_notification_purge()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var now = host.Factory.Clock.GetLocalNow().DateTime;
        var old = At(now.AddMonths(-13));
        var employee = await host.ScalarAsync<string>("SELECT TOP 1 CONVERT(nvarchar(36), Id) FROM Employes");
        if (employee is null)
        {
            await GedFixture.CreateUserAsync(host.Services, $"n-{Guid.NewGuid():N}@africagoldenbank.com", Models.Enums.RoleNames.AgentBancaire);
            employee = await host.ScalarAsync<string>("SELECT TOP 1 CONVERT(nvarchar(36), Id) FROM Employes");
        }

        var notification = Guid.NewGuid();
        await host.ScalarAsync<int>(
            "INSERT INTO Notifications (Id, DestinataireId, Titre, Message, Type, EstLue, EmailEnvoye, DateCreation) VALUES " +
            $"('{notification}', '{employee}', N't', N'm', 0, 0, 0, '{old}'); " +
            "INSERT INTO CourrielsSortants (Id, Destinataire, Sujet, Corps, Statut, NombreTentatives, DateProchaineTentative, DateCreation, NotificationId) VALUES " +
            $"(NEWID(), N'a@x.com', N'of-a-notification', N'', 2, 1, '{old}', '{old}', '{notification}'); SELECT 1");

        using var scope = host.Services.CreateScope();
        var purged = await EmailRetention.PurgeFinishedAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), now.AddMonths(-12));

        Assert.Equal(0, purged);
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Sujet = N'of-a-notification'"));
    }
}
