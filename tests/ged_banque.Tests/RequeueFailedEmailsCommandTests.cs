using ged_banque.Cli;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>--requeue-failed-emails: the notifications that failed for good (a relay down for hours) come back in the queue with their text.</summary>
public sealed class RequeueFailedEmailsCommandTests
{
    // These tests notify addresses of other organisations: the mode the bank may choose (the default refuses them).
    private static readonly Dictionary<string, string> ExternalRecipientsAllowed = new() { ["Announcements:AllowExternalRecipients"] = "true" };
    private static readonly Dictionary<string, string> CliExternal = new() { ["Announcements__AllowExternalRecipients"] = "true" };

    [Fact]
    public async Task A_failed_notification_that_breaks_today_s_rules_stays_in_failure()
    {
        await using var host = await IsolatedHost.CreateAsync(ExternalRecipientsAllowed);
        _ = host.Factory.Server;
        var clean = await PublishedDocuments.CreateAsync(host, "Propre");
        var linked = await PublishedDocuments.CreateAsync(host, "Lien");
        await PublishedDocuments.NotifyAsync(host, clean.DocumentId, clean.AuthorId, "x@africagoldenbank.com dehors@exemple.com");
        await PublishedDocuments.NotifyAsync(host, linked.DocumentId, linked.AuthorId, "y@africagoldenbank.com");
        // A notification queued before the rules (its text holds a link of the author's choosing).
        await host.ScalarAsync<int>($"UPDATE PublicationAnnouncements SET Body = N'Mettez à jour vos accès : https://banque-securite.com' WHERE DocumentId = '{linked.DocumentId}'; SELECT 1");
        await FailAsync(host, "1 = 1");

        // The command runs with the default rules: addresses outside the bank are not allowed.
        var (exit, output, error) = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name]);

        Assert.True(exit == AdminExitCode.Success, error + output);
        Assert.Contains("1 e-mail(s) remis en file", output);
        Assert.Contains("2 e-mail(s) laissé(s) en échec : leur texte contient un lien ou leur destinataire est hors des domaines de la banque.", output);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'x@africagoldenbank.com'"));
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'dehors@exemple.com'"));
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'y@africagoldenbank.com'"));
    }

    private static async Task FailAsync(IsolatedHost host, string where) =>
        await host.ScalarAsync<int>(
            $"UPDATE CourrielsSortants SET Statut = 3, Corps = N'', NombreTentatives = 8, DerniereErreur = N'421 relay down' WHERE {where}; SELECT @@ROWCOUNT");

    [Fact]
    public async Task A_failed_notification_comes_back_with_its_text_and_a_blocked_one_does_not()
    {
        await using var host = await IsolatedHost.CreateAsync(ExternalRecipientsAllowed);
        _ = host.Factory.Server;
        var ok = await PublishedDocuments.CreateAsync(host, "Ok");
        var blocked = await PublishedDocuments.CreateAsync(host, "Blocked");
        await PublishedDocuments.NotifyAsync(host, ok.DocumentId, ok.AuthorId, "a@exemple.com b@exemple.com");
        await PublishedDocuments.NotifyAsync(host, blocked.DocumentId, blocked.AuthorId, "c@exemple.com");
        await host.ScalarAsync<int>($"UPDATE Documents SET EstBloque = 1 WHERE Id = '{blocked.DocumentId}'; SELECT 1");
        await FailAsync(host, "1 = 1");

        var (exit, output, error) = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name], CliExternal);

        Assert.True(exit == AdminExitCode.Success, error + output);
        Assert.Contains("2 e-mail(s) remis en file", output);
        Assert.Contains("1 e-mail(s) laissé(s) en échec", output);

        // The two messages of the live notification are waiting again, with the text kept in the notification and signed again
        // by its author (a requeued e-mail never leaves unsigned).
        Assert.Equal(2, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Statut = 0 AND NombreTentatives = 0 AND DerniereErreur IS NULL "
            + "AND Corps LIKE N'Texte de la notification' + CHAR(10) + CHAR(10) + N'--' + CHAR(10) + N'Message rédigé par % (%) et envoyé par la GED.' + CHAR(10) + N'La GED ne vous demande jamais de mot de passe ni de code par e-mail.'"));
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'c@exemple.com'"));
    }

    [Fact]
    public async Task A_dry_run_changes_nothing_and_a_message_that_is_not_a_notification_is_reported()
    {
        await using var host = await IsolatedHost.CreateAsync(ExternalRecipientsAllowed);
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Doc");
        await PublishedDocuments.NotifyAsync(host, doc.DocumentId, doc.AuthorId, "a@exemple.com");
        var now = host.Factory.Clock.GetLocalNow().DateTime.ToString("yyyy-MM-dd HH:mm:ss");
        await host.ScalarAsync<int>(
            "INSERT INTO CourrielsSortants (Id, Destinataire, Sujet, Corps, Statut, NombreTentatives, DateProchaineTentative, DateCreation) VALUES " +
            $"(NEWID(), N'other@exemple.com', N'not a notification', N'', 3, 8, '{now}', '{now}'); SELECT 1");
        await FailAsync(host, "Destinataire = N'a@exemple.com'");

        var dry = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name, RequeueFailedEmailsCommand.DryRunFlag], CliExternal);

        Assert.True(dry.ExitCode == AdminExitCode.Success, dry.Error + dry.Output);
        Assert.Contains("(simulation) 1 e-mail(s) remis en file", dry.Output);
        Assert.Contains("ne sont pas ceux d'une notification", dry.Output);
        Assert.Equal(2, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Statut = 3"));

        var real = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name], CliExternal);
        Assert.True(real.ExitCode == AdminExitCode.Success, real.Error + real.Output);
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants WHERE Statut = 0 AND Destinataire = N'a@exemple.com'"));
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'other@exemple.com'")); // never put back
    }

    [Fact]
    public async Task Only_the_failures_since_the_given_date_come_back_and_a_wrong_date_is_a_usage_error()
    {
        await using var host = await IsolatedHost.CreateAsync(ExternalRecipientsAllowed);
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Doc");
        await PublishedDocuments.NotifyAsync(host, doc.DocumentId, doc.AuthorId, "old@exemple.com recent@exemple.com");
        await FailAsync(host, "1 = 1");
        await host.ScalarAsync<int>("UPDATE CourrielsSortants SET DateCreation = DATEADD(DAY, -30, DateCreation) WHERE Destinataire = N'old@exemple.com'; SELECT 1");

        var wrong = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name, RequeueFailedEmailsCommand.SinceFlag, "hier"], CliExternal);
        Assert.Equal(AdminExitCode.Usage, wrong.ExitCode);

        var week = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name], CliExternal); // default: the last 7 days
        Assert.True(week.ExitCode == AdminExitCode.Success, week.Error + week.Output);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'recent@exemple.com'")); // back
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'old@exemple.com'"));     // too old

        var since = host.Factory.Clock.GetLocalNow().DateTime.AddDays(-60).ToString("yyyy-MM-dd");
        var all = await AdminProcess.RunAsync(host, [RequeueFailedEmailsCommand.Name, RequeueFailedEmailsCommand.SinceFlag, since], CliExternal);
        Assert.True(all.ExitCode == AdminExitCode.Success, all.Error + all.Output);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT Statut FROM CourrielsSortants WHERE Destinataire = N'old@exemple.com'"));
    }
}
