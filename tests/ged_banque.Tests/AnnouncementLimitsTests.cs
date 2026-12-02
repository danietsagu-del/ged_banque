using System.Net;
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

/// <summary>
/// The limits around the notification by e-mail: a daily ceiling per author, the addresses outside the bank counted and traced, the
/// e-mails tied to their notification, and a message that does not leave when its document was blocked or archived meanwhile.
/// </summary>
public sealed class AnnouncementLimitsTests
{
    private static readonly Dictionary<string, string> Settings = new()
    {
        ["Account:AllowedEmailDomains:0"] = "africagoldenbank.com",
        ["Announcements:MaxRecipientsPerDay"] = "3",
        // These tests send to other organisations: the mode the bank may choose (the default refuses them: AnnouncementRelayTests).
        ["Announcements:AllowExternalRecipients"] = "true",
        ["BackgroundServices:EmailDispatchEnabled"] = "true",
        ["Email:IntervalleExpeditionSecondes"] = "1"
    };

    private sealed class CapturingEmail : IServiceEmail
    {
        public bool IsActive => true;
        public List<string> Recipients { get; } = [];

        public Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default)
        {
            lock (Recipients) Recipients.Add(destinataire);
            return Task.FromResult<string?>(null);
        }
    }

    private static async Task<(IsolatedHost Host, CapturingEmail Email)> NewHostAsync()
    {
        var email = new CapturingEmail();
        var host = await IsolatedHost.CreateAsync(Settings, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(email);
        });
        _ = host.Factory.Server;
        return (host, email);
    }

    private static Task<(Guid DocumentId, Guid AuthorId, string AuthorEmail)> NewDocumentAsync(IsolatedHost host, string title, string direction = "AUD") =>
        PublishedDocuments.CreateAsync(host, title, direction);

    private static Task<AnnouncementOutcome> SendAsync(IsolatedHost host, Guid documentId, Guid authorId, string recipients) =>
        PublishedDocuments.NotifyAsync(host, documentId, authorId, recipients);

    [Fact]
    public async Task One_author_cannot_notify_more_than_the_daily_ceiling_but_another_can_and_the_next_day_starts_again()
    {
        var (host, _) = await NewHostAsync();
        await using var _ = host;
        var a = await NewDocumentAsync(host, "A");
        var b = await NewDocumentAsync(host, "B");
        var c = await NewDocumentAsync(host, "C");

        Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, a.DocumentId, a.AuthorId, "p1@exemple.com p2@exemple.com")).Kind);

        // 2 already today, 2 more would make 4 > 3: refused, nothing written.
        var refused = await SendAsync(host, b.DocumentId, a.AuthorId, "p3@exemple.com p4@exemple.com");
        Assert.Equal(AnnouncementOutcomeKind.Invalid, refused.Kind);
        Assert.Contains("Plafond quotidien", refused.Message);
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM PublicationAnnouncements"));

        // One more fits (3 of 3); then nothing more today.
        Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, b.DocumentId, a.AuthorId, "p3@exemple.com")).Kind);
        Assert.Equal(AnnouncementOutcomeKind.Invalid, (await SendAsync(host, c.DocumentId, a.AuthorId, "p5@exemple.com")).Kind);

        // Another person has their own ceiling.
        Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, c.DocumentId, b.AuthorId, "p6@exemple.com")).Kind);

        // The next day the first author may notify again.
        var d = await NewDocumentAsync(host, "D");
        host.Factory.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, d.DocumentId, a.AuthorId, "p7@exemple.com")).Kind);
    }

    [Fact]
    public async Task The_outcome_counts_the_addresses_outside_the_bank_and_those_without_access()
    {
        var (host, _) = await NewHostAsync();
        await using var _ = host;
        var doc = await NewDocumentAsync(host, "A");
        var reader = $"reader-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, reader, RoleNames.AgentBancaire, "AUD");

        var outcome = await SendAsync(host, doc.DocumentId, doc.AuthorId, $"{reader} un.collegue@gmail.com autre@exemple.org");

        Assert.Equal(AnnouncementOutcomeKind.Sent, outcome.Kind);
        Assert.Equal(3, outcome.RecipientCount);
        Assert.Equal(2, outcome.ExternalCount);          // gmail.com and exemple.org are not bank domains
        Assert.Equal(2, outcome.WithoutAccessCount);     // no account: they get the message but cannot open the document
    }

    [Fact]
    public async Task The_page_traces_the_external_addresses_in_the_audit_and_shows_a_count_not_the_addresses()
    {
        var (host, _) = await NewHostAsync();
        await using var _ = host;
        var doc = await NewDocumentAsync(host, "A");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, doc.AuthorEmail, GedFixture.TestPassword)).StatusCode);

        var page = await (await client.GetAsync($"/Documents/Annoncer/{doc.DocumentId}")).Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var sent = await client.PostAsync("/Documents/Annoncer", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["DocumentId"] = doc.DocumentId.ToString(),
            ["Recipients"] = "un.collegue@gmail.com", ["Subject"] = "Objet", ["Body"] = "Texte"
        }));
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);

        var fiche = WebUtility.HtmlDecode(await (await client.GetAsync(sent.Headers.Location)).Content.ReadAsStringAsync());
        Assert.Contains("Notification envoyée à 1 destinataire(s)", fiche);
        Assert.Contains("1 adresse(s) ne correspondent à aucun compte autorisé", fiche);
        Assert.DoesNotContain("un.collegue@gmail.com", fiche); // a count, never the addresses (nothing to test an address with)

        await using var db = host.NewContext();
        var audit = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.TypeAction == TypeActionAudit.PublicationAnnounced);
        Assert.Contains("dont 1 hors des domaines de la banque", audit.Details);
        Assert.DoesNotContain("gmail.com", audit.Details); // the audit keeps no address either
    }

    [Fact]
    public async Task The_e_mails_of_a_notification_are_tied_to_it()
    {
        var (host, _) = await NewHostAsync();
        await using var _ = host;
        var doc = await NewDocumentAsync(host, "A");

        await SendAsync(host, doc.DocumentId, doc.AuthorId, "p1@exemple.com p2@exemple.com");

        Assert.Equal(2, await host.ScalarAsync<int>(
            "SELECT COUNT(*) FROM CourrielsSortants c JOIN PublicationAnnouncements a ON a.Id = c.PublicationAnnouncementId WHERE a.DocumentId = '" + doc.DocumentId + "'"));
    }

    [Fact]
    public async Task A_message_does_not_leave_when_its_document_was_blocked_or_archived_meanwhile()
    {
        var (host, email) = await NewHostAsync();
        await using var _ = host;
        // The queue is not drained yet: the sender is held back while the schema is "not ready", so the state can change first.
        var schema = host.Services.GetRequiredService<ged_banque.Data.SchemaState>();
        schema.IsReady = false;
        var blocked = await NewDocumentAsync(host, "Blocked");
        var archived = await NewDocumentAsync(host, "Archived");
        var normal = await NewDocumentAsync(host, "Normal");
        // Each author notifies one person (ceiling 3): distinct addresses to tell the messages apart.
        await SendAsync(host, blocked.DocumentId, blocked.AuthorId, "blocked@exemple.com");
        await SendAsync(host, archived.DocumentId, archived.AuthorId, "archived@exemple.com");
        await SendAsync(host, normal.DocumentId, normal.AuthorId, "normal@exemple.com");

        await host.ScalarAsync<int>($"UPDATE Documents SET EstBloque = 1 WHERE Id = '{blocked.DocumentId}'; SELECT 1");
        await host.ScalarAsync<int>($"UPDATE Documents SET Statut = {(int)StatutDocument.Archive} WHERE Id = '{archived.DocumentId}'; SELECT 1");

        // Wait until the sender has handled ALL three lines (sent or cancelled): it does not take them in a guaranteed order, so the
        // normal message may leave before the two others are looked at.
        schema.IsReady = true;
        string addresses = "N'blocked@exemple.com', N'archived@exemple.com', N'normal@exemple.com'";
        for (var wait = 0; wait < 40 && (!email.Recipients.Contains("normal@exemple.com")
                 || await host.ScalarAsync<int>($"SELECT COUNT(*) FROM CourrielsSortants WHERE Destinataire IN ({addresses}) AND [Statut] IN ({(int)StatutCourriel.EnAttente}, {(int)StatutCourriel.EnCours})") > 0); wait++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(300);
        }

        Assert.Contains("normal@exemple.com", email.Recipients);
        Assert.DoesNotContain("blocked@exemple.com", email.Recipients);
        Assert.DoesNotContain("archived@exemple.com", email.Recipients);
        foreach (var address in new[] { "blocked@exemple.com", "archived@exemple.com" })
        {
            Assert.Equal(3, await host.ScalarAsync<int>($"SELECT [Statut] FROM CourrielsSortants WHERE Destinataire = N'{address}'"));
            Assert.Equal(0, await host.ScalarAsync<int>($"SELECT LEN([Corps]) FROM CourrielsSortants WHERE Destinataire = N'{address}'"));
            Assert.Contains("Annulé", await host.ScalarAsync<string>($"SELECT DerniereErreur FROM CourrielsSortants WHERE Destinataire = N'{address}'"));
        }
    }
}
