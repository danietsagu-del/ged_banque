using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// An announcement leaves from the official address of the application: it cannot carry a link of the author's choosing, it always
/// names its author, it reaches only the bank's addresses unless the bank allows more, and two sends at once cannot pass the daily ceiling.
/// </summary>
public sealed class AnnouncementRelayTests
{
    // ---- The rules, without a host ----

    [Theory]
    [InlineData("Voir http://exemple.com", "http://")]
    [InlineData("Voir HTTPS://exemple.com/login", "HTTPS://")]
    [InlineData("https ://exemple.com", "https ://")]
    [InlineData("voirhttps://evil.com", "https://")]                        // glued to a word: still linked by mail clients
    [InlineData("1https://evil.com", "https://")]
    [InlineData("_https://evil.com", "https://")]
    [InlineData("ftp://serveur/fichier", "ftp://")]
    [InlineData("file:///C:/x", "file://")]
    [InlineData("smb://serveur/partage", "smb://")]
    [InlineData("javascript:alert(1)", "javascript:")]
    [InlineData("VBScript:x", "VBScript:")]
    [InlineData("data:text/html;base64,xx", "data:")]
    [InlineData("mailto:x@evil.com", "mailto:")]
    [InlineData("ms-word:ofe|u|http", "ms-word:")]
    [InlineData("rendez-vous sur www.exemple.com", "www.")]
    [InlineData("voirwww.exemple.intranet", "www.")]                       // www. glued to a word
    [InlineData(@"le partage \\serveur\docs", @"\\s")]
    [InlineData("exemple.com/login", "exemple.com")]
    [InlineData("Allez sur banque-securite.com maintenant", "banque-securite.com")]  // a bare domain
    [InlineData("evil.com:8080", "evil.com")]
    [InlineData("evil.com?x=1", "evil.com")]
    [InlineData("xn--80ak6aa92e.com", "xn--80ak6aa92e.com")]
    [InlineData("le site banque.ci", "banque.ci")]
    [InlineData("10.0.0.1/login", "10.0.0.1/")]
    [InlineData("serveur 10.0.0.1:8080", "10.0.0.1:")]
    [InlineData("evil.co", "evil.co")]
    [InlineData("evil.dev/x", "evil.dev")]
    [InlineData("ged-agb.help", "ged-agb.help")]
    [InlineData("voir .evil.com", "evil.com")]                              // a dot before the domain
    [InlineData("https://ged.test.evil.com/", "https://")]                  // starts like the application, another host
    [InlineData("https://ged.test@evil.com/", "https://")]
    [InlineData("https://ged.test/x?retour=https://evil.com", "https://")]  // the application's link carrying another one
    public void A_text_may_hold_no_link_but_the_application_s_own(string text, string found) =>
        Assert.Equal(found, AnnouncementRules.FindForeignLink(text, "https://ged.test/"));

    [Theory]
    [InlineData("https://ged.test/Documents/Details/1")]                     // the application itself
    [InlineData("HTTPS://GED.TEST/Documents/Details/1")]
    [InlineData("Écrivez à secretariat@africagoldenbank.com")]               // an e-mail address is not a link (design: see the brief)
    [InlineData("Date : 12/03/2026, version 2.1, réf. NSE-0001.")]
    [InlineData("Note : à lire avant le 15/12.")]
    [InlineData("procedure.pdf est en ligne, annexe.pdf/xlsx aussi")]
    [InlineData("Contact: marie.dupont/RH, Direction.Audit/RH, M.Dupont/Mme")]
    [InlineData("Réf. : 2024/15, art. L.311-1, v2.1/annexe, N° 12/2026, et/ou, S.A./SARL")]
    [InlineData("Les data : 5, ce file: x, le suivi https : non")]
    [InlineData("Fin de la phrase.De plus, voir le point.Ne pas oublier.")] // a missing space is not a domain
    [InlineData("version 1.2.3 du 01.02.2026")]
    [InlineData("chapitre 4.2.1.1, art. 3.1.2.4 du règlement, version 2.1.0.5, tél. 07.12.34.56")] // numbering, not an address
    [InlineData("")]
    public void Ordinary_bank_text_holds_no_link(string text) =>
        Assert.Null(AnnouncementRules.FindForeignLink(text, "https://ged.test/"));

    [Fact]
    public void Without_a_public_address_every_link_is_foreign_and_bank_domains_are_compared_exactly()
    {
        Assert.Equal("https://", AnnouncementRules.FindForeignLink("https://ged.test/Documents/Details/1", null));
        Assert.Equal("Le message ne peut pas contenir de lien (« www. ») : seuls les liens vers la GED sont acceptés.", AnnouncementRules.LinkRefusal("www."));

        var domains = AnnouncementRules.BankDomains([" @africagoldenbank.com ", "", "agb.ci"]);
        Assert.Equal(["africagoldenbank.com", "agb.ci"], domains);
        Assert.True(AnnouncementRules.IsBankAddress("a@africagoldenbank.com", domains));
        Assert.True(AnnouncementRules.IsBankAddress("a@AGB.CI", domains));
        Assert.False(AnnouncementRules.IsBankAddress("a@evil-africagoldenbank.com", domains));
        Assert.False(AnnouncementRules.IsBankAddress("a@africagoldenbank.com.evil.com", domains));
        Assert.False(AnnouncementRules.IsBankAddress("a@mail.africagoldenbank.com", domains)); // exact: no sub-domain
        Assert.False(AnnouncementRules.IsBankAddress("a@anything.org", AnnouncementRules.BankDomains(["@"]))); // a list cleaned to nothing accepts nothing

        // Outside the bank: never when no domain is configured at all (Development), always when the list cleans down to nothing.
        Assert.False(AnnouncementRules.IsOutsideTheBank("a@anything.org", []));
        Assert.True(AnnouncementRules.IsOutsideTheBank("a@africagoldenbank.com", ["@"]));
        Assert.False(AnnouncementRules.IsOutsideTheBank("a@africagoldenbank.com", ["africagoldenbank.com"]));
        Assert.True(AnnouncementRules.IsOutsideTheBank("a@gmail.com", ["africagoldenbank.com"]));
    }

    [Fact]
    public void The_signature_keeps_to_one_line_whatever_the_names_hold()
    {
        string footer = AnnouncementRules.Footer("Awa\nKouassi\u0007", "Direction\r\ndes Opérations");
        Assert.Equal("\n\n--\nMessage rédigé par Awa Kouassi (Direction des Opérations) et envoyé par la GED.\n"
                     + "La GED ne vous demande jamais de mot de passe ni de code par e-mail.", footer);
        Assert.Contains("Message rédigé par Awa Kouassi et envoyé", AnnouncementRules.Footer("Awa Kouassi", "  "));
    }

    [Fact]
    public void A_crafted_text_is_read_in_linear_time()
    {
        foreach (var text in new[] { string.Concat(Enumerable.Repeat("a.", 2500)), string.Concat(Enumerable.Repeat("a-", 2500)), string.Concat(Enumerable.Repeat("a.b", 1666)) })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            AnnouncementRules.FindForeignLink(text, "https://ged.test/");
            Assert.True(watch.ElapsedMilliseconds < 200, $"{watch.ElapsedMilliseconds} ms for a crafted text");
        }
    }

    // ---- Through the service and the page ----

    private static Task<IsolatedHost> HostAsync(bool allowExternal = false, int ceiling = 200) => IsolatedHost.CreateAsync(new Dictionary<string, string>
    {
        ["Account:AllowedEmailDomains:0"] = "africagoldenbank.com",
        ["Announcements:MaxRecipientsPerDay"] = ceiling.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Announcements:AllowExternalRecipients"] = allowExternal ? "true" : "false"
    });

    private static async Task<AnnouncementOutcome> SendAsync(IsolatedHost host, Guid documentId, Guid authorId, string recipients, string subject = "Objet", string body = "Texte")
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var author = await db.Employes.SingleAsync(e => e.Id == authorId);
        return await scope.ServiceProvider.GetRequiredService<IPublicationAnnouncementService>().SendAsync(documentId, subject, body, recipients, author);
    }

    [Fact]
    public async Task The_message_is_signed_by_the_server_with_the_author_and_their_direction()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Signée", "AUD");

        Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com", body: "Bonjour à tous.")).Kind);

        await using var db = host.NewContext();
        var author = await db.Employes.AsNoTracking().Include(e => e.Direction).SingleAsync(e => e.Id == doc.AuthorId);
        var mail = await db.CourrielsSortants.AsNoTracking().SingleAsync(c => c.Destinataire == "a@africagoldenbank.com");
        Assert.StartsWith("Bonjour à tous.", mail.Corps);
        Assert.EndsWith(AnnouncementRules.Footer($"{author.Prenom} {author.Nom}", author.Direction.Nom), mail.Corps);
        Assert.Contains($"Message rédigé par {author.Prenom} {author.Nom} ({author.Direction.Nom})", mail.Corps);
        Assert.Contains("ne vous demande jamais de mot de passe", mail.Corps);
        // What the author typed is what the history shows.
        Assert.Equal("Bonjour à tous.", (await db.PublicationAnnouncements.AsNoTracking().SingleAsync()).Body);
    }

    [Fact]
    public async Task A_link_in_the_subject_or_the_text_refuses_the_send_and_the_default_text_is_accepted()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Liens", "AUD");

        var inBody = await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com", body: "Mettez à jour vos accès : https://banque-securite.com");
        Assert.Equal(AnnouncementOutcomeKind.Invalid, inBody.Kind);
        Assert.Equal(AnnouncementRules.LinkRefusal("https://"), inBody.Message);
        var inSubject = await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com", subject: "Urgent www.banque-securite.com");
        Assert.Equal(AnnouncementRules.LinkRefusal("www."), inSubject.Message);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM PublicationAnnouncements"));

        // The text proposed by the application links to the document itself: accepted.
        using (var scope = host.Services.CreateScope())
        {
            var draft = await scope.ServiceProvider.GetRequiredService<IPublicationAnnouncementService>().DraftAsync(doc.DocumentId);
            Assert.Contains("https://ged.test/Documents/Details/", draft!.Body);
            Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com", draft.Subject, draft.Body)).Kind);
        }
    }

    [Fact]
    public async Task An_address_outside_the_bank_is_refused_by_default_and_named_and_accepted_when_the_bank_allows_it()
    {
        await using (var host = await HostAsync())
        {
            _ = host.Factory.Server;
            var doc = await PublishedDocuments.CreateAsync(host, "Externe", "AUD");
            var refused = await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com x@gmail.com y@africagoldenbank.com.evil.com");
            Assert.Equal(AnnouncementOutcomeKind.Invalid, refused.Kind);
            Assert.Equal("Adresse(s) hors des domaines de la banque : x@gmail.com, y@africagoldenbank.com.evil.com. "
                         + "Les notifications ne partent qu'aux adresses @africagoldenbank.com.", refused.Message);
            Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM CourrielsSortants"));
            Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com")).Kind);
        }

        // A domain setting that cleans down to nothing (a typo such as "@") accepts no address, never every address.
        await using (var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Account:AllowedEmailDomains:0"] = "@" }))
        {
            _ = host.Factory.Server;
            var doc = await PublishedDocuments.CreateAsync(host, "Domaine vide", "AUD");
            Assert.Equal(AnnouncementOutcomeKind.Invalid, (await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com")).Kind);
        }

        await using (var host = await HostAsync(allowExternal: true))
        {
            _ = host.Factory.Server;
            var doc = await PublishedDocuments.CreateAsync(host, "Externe permis", "AUD");
            var sent = await SendAsync(host, doc.DocumentId, doc.AuthorId, "a@africagoldenbank.com x@gmail.com");
            Assert.Equal(AnnouncementOutcomeKind.Sent, sent.Kind);
            Assert.Equal(1, sent.ExternalCount);
        }
    }

    [Fact]
    public async Task Two_sends_of_one_author_at_the_same_time_cannot_both_pass_the_daily_ceiling()
    {
        await using var host = await HostAsync(ceiling: 3);
        _ = host.Factory.Server;
        var a = await PublishedDocuments.CreateAsync(host, "A", "AUD");
        var b = await PublishedDocuments.CreateAsync(host, "B", "AUD");
        // The same person notifies about both documents: both sends count against one ceiling.

        for (int round = 0; round < 5; round++)
        {
            await host.ScalarAsync<int>("DELETE FROM CourrielsSortants; DELETE FROM PublicationAnnouncements; SELECT 1");
            var outcomes = await Task.WhenAll(
                SendAsync(host, a.DocumentId, a.AuthorId, "p1@africagoldenbank.com p2@africagoldenbank.com"),
                SendAsync(host, b.DocumentId, a.AuthorId, "p3@africagoldenbank.com p4@africagoldenbank.com"));

            Assert.Equal(1, outcomes.Count(o => o.Kind == AnnouncementOutcomeKind.Sent));
            Assert.Contains(outcomes, o => o.Kind == AnnouncementOutcomeKind.Invalid && o.Message!.Contains("Plafond quotidien"));
            Assert.Equal(2, await host.ScalarAsync<int>("SELECT SUM(RecipientCount) FROM PublicationAnnouncements"));
        }
    }

    [Fact]
    public async Task The_page_shows_the_refusal_and_the_compose_window_says_the_rules()
    {
        await using var host = await HostAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Page", "AUD");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, doc.AuthorEmail, GedFixture.TestPassword)).StatusCode);

        var page = WebUtility.HtmlDecode(await (await client.GetAsync($"/Documents/Annoncer/{doc.DocumentId}")).Content.ReadAsStringAsync());
        Assert.Contains("Le message est signé de votre nom par la GED.", page);
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        var refused = await client.PostAsync("/Documents/Annoncer", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["DocumentId"] = doc.DocumentId.ToString(),
            ["Recipients"] = "collegue@gmail.com", ["Subject"] = "Objet", ["Body"] = "Texte"
        }));
        var html = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
        Assert.Contains("Adresse(s) hors des domaines de la banque : collegue@gmail.com.", html);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM PublicationAnnouncements"));
    }
}
