using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// E-mail announcement of a published version: the recipients are exactly the people who may see the document (the
/// access policy read from the other side), a version is announced once, and only a subject who may edit the document
/// prepares and sends it.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class PublicationAnnouncementTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private async Task<(HttpClient Client, string Email)> SignInAsync(string role, string direction)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role, direction);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return (client, email);
    }

    private static string Token(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string token, Guid documentId, string recipients,
        string subject = "Objet de test", string body = "Message de test")
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("__RequestVerificationToken", token), new("DocumentId", documentId.ToString()),
            new("Recipients", recipients), new("Subject", subject), new("Body", body)
        };
        return client.PostAsync("/Documents/Annoncer", new FormUrlEncodedContent(fields));
    }

    private Task<int> CountAsync(Func<ApplicationDbContext, Task<int>> query) =>
        InScopeAsync(sp => query(sp.GetRequiredService<ApplicationDbContext>()));

    [Fact]
    public async Task The_recipients_are_exactly_the_accounts_the_access_policy_lets_see_the_document()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        string Email(string name) => $"{name}-{Guid.NewGuid():N}@africagoldenbank.com";
        var people = new Dictionary<string, string>
        {
            ["admin"] = await fixture.CreateUserAsync(Email("admin"), RoleNames.AdministrateurIT, "AUD"),
            ["editorAUD"] = await fixture.CreateUserAsync(Email("editoraud"), RoleNames.Editeur, "AUD"),
            ["agentJUR"] = await fixture.CreateUserAsync(Email("agentjur"), RoleNames.AgentBancaire, "JUR"),
            ["agentCRED"] = await fixture.CreateUserAsync(Email("agentcred"), RoleNames.AgentBancaire, "CRED"),
            ["hrDCH"] = await fixture.CreateUserAsync(Email("hrdch"), RoleNames.HumanResources, "DCH"),
            ["inactiveAgent"] = await fixture.CreateUserAsync(Email("inactive"), RoleNames.AgentBancaire, "AUD")
        };

        var failures = await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            (await db.Users.SingleAsync(u => u.Id == people["inactiveAgent"])).EstActif = false;
            await db.SaveChangesAsync();

            var policy = sp.GetRequiredService<IDocumentAccessPolicy>();
            var loader = sp.GetRequiredService<IAccessSubjectLoader>();
            var list = new List<string>();
            foreach (var (key, documentId) in data.Documents)
            {
                var readers = (await policy.UsersWhoMaySeeAsync(documentId)).Select(r => r.UserId).ToHashSet();
                foreach (var (name, userId) in people)
                {
                    var subject = (await loader.LoadAsync(userId))!;
                    bool sees = await policy.FilterVisible(subject, db.Documents.Where(d => d.Id == documentId)).AnyAsync();
                    if (sees != readers.Contains(userId)) list.Add($"{name}/{key}: visible={sees}, recipient={readers.Contains(userId)}");
                }
            }

            return list;
        });

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task The_readers_lookup_can_be_limited_to_the_given_addresses()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (_, audAgent) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var (_, jurAgent) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var d3 = data.Documents["D3"]; // restricted to AUD

        var (all, onlyAud, onlyJur, mixedCase) = await InScopeAsync(async sp =>
        {
            var policy = sp.GetRequiredService<IDocumentAccessPolicy>();
            return ((await policy.UsersWhoMaySeeAsync(d3)).Select(r => r.Email).ToList(),
                    (await policy.UsersWhoMaySeeAsync(d3, [audAgent])).Select(r => r.Email).ToList(),
                    (await policy.UsersWhoMaySeeAsync(d3, [jurAgent])).Select(r => r.Email).ToList(),
                    (await policy.UsersWhoMaySeeAsync(d3, [audAgent.ToUpperInvariant(), "inconnu@exemple.com"])).Select(r => r.Email).ToList());
        });

        Assert.Contains(audAgent, all);
        Assert.Equal([audAgent], onlyAud);
        Assert.Empty(onlyJur);                 // an account of another direction does not see D3
        Assert.Equal([audAgent], mixedCase);   // case-insensitive, and an unknown address gives nothing
    }

    [Fact]
    public async Task The_publisher_types_the_addresses_and_the_message_goes_to_those_addresses_only_once()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (editor, _) = await SignInAsync(RoleNames.Editeur, "AUD");
        var (_, jurAgent) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var (_, audAgent) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var d3 = data.Documents["D3"]; // AUD document restricted to AUD
        const string outsider = "collegue.externe@gmail.com";

        var page = await editor.GetAsync($"/Documents/Annoncer/{d3}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
        Assert.Contains("Nouvelle publication", html); // the prefilled subject
        Assert.Contains("Nouveau message", html);       // the window of a mail client: title, then "Destinataires" and "Objet" fields
        Assert.Contains("placeholder=\"Destinataires\"", html);
        Assert.Contains("placeholder=\"Objet\"", html);
        Assert.Contains(">Envoyer</button>", html);
        Assert.Contains("name=\"Recipients\"", html); // the publisher types the addresses ...
        Assert.DoesNotContain("DirectionIds", html);   // ... there is no list of directions any more
        var token = Token(html);

        // One address is not an address: nothing is sent and the form says which one.
        var invalid = await PostAsync(editor, token, d3, $"{audAgent}; pas-une-adresse", "Objet modifié", "Texte modifié");
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("pas-une-adresse", WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync()));
        Assert.Equal(0, await CountAsync(db => db.PublicationAnnouncements.CountAsync()));

        // Typed with different separators and a repeated address in another case.
        var send = await PostAsync(editor, token, d3, $"{audAgent}\n{outsider.ToUpperInvariant()}, {audAgent.ToUpperInvariant()}", "Objet modifié", "Texte modifié");
        Assert.Equal(HttpStatusCode.Redirect, send.StatusCode);

        var (announcement, queued) = await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            return (await db.PublicationAnnouncements.AsNoTracking().SingleAsync(),
                    await db.CourrielsSortants.AsNoTracking().Where(c => c.Sujet == "Objet modifié").Select(c => c.Destinataire).ToListAsync());
        });
        Assert.Equal(2, announcement.RecipientCount);
        Assert.Equal(new[] { audAgent.ToLowerInvariant(), outsider }.Order(), queued.Order());
        Assert.Equal(new[] { audAgent.ToLowerInvariant(), outsider }.Order(), announcement.Recipients.Split(';').Order()); // kept for the history
        Assert.DoesNotContain(jurAgent, queued);
        Assert.Equal(1, await CountAsync(db => db.AuditLogs.CountAsync(a => a.TypeAction == TypeActionAudit.PublicationAnnounced)));

        // The fiche tells how many typed addresses have no account allowed to open the document (a count: no address is given back).
        var fiche = WebUtility.HtmlDecode(await (await editor.GetAsync(send.Headers.Location)).Content.ReadAsStringAsync());
        Assert.Contains("Notification envoyée à 2 destinataire(s)", fiche);
        Assert.Contains("1 adresse(s) ne correspondent à aucun compte autorisé", fiche);
        Assert.DoesNotContain(outsider, fiche);

        // Every e-mail of the notification is tied to it (history, cancellation).
        Assert.Equal(2, await CountAsync(db => db.CourrielsSortants.CountAsync(c => c.PublicationAnnouncementId == announcement.Id)));

        // A second send of the same version: refused, nothing queued again.
        var again = await PostAsync(editor, token, d3, jurAgent, "Objet modifié", "Texte modifié");
        Assert.Equal(HttpStatusCode.Redirect, again.StatusCode);
        Assert.Equal(1, await CountAsync(db => db.PublicationAnnouncements.CountAsync()));
        Assert.Equal(2, await CountAsync(db => db.CourrielsSortants.CountAsync(c => c.Sujet == "Objet modifié")));
        Assert.Contains("déjà été notifiée", WebUtility.HtmlDecode(await (await editor.GetAsync($"/Documents/Annoncer/{d3}")).Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task From_the_fiche_the_compose_panel_opens_over_the_page_and_an_error_keeps_the_fiche()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (editor, _) = await SignInAsync(RoleNames.Editeur, "AUD");
        var (agent, _) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var d3 = data.Documents["D3"]; // AUD document: the AUD editor may publish and notify
        const string closedPanel = "id=\"ged-compose\" aria-label=\"Nouveau message\" hidden";

        // The button does not leave the fiche: the panel is already in the page, closed.
        var fiche = WebUtility.HtmlDecode(await (await editor.GetAsync($"/Documents/Details/{d3}")).Content.ReadAsStringAsync());
        Assert.Contains("Notifier par mail", fiche);
        Assert.Contains("data-compose-open", fiche);
        // The button is a link to the dedicated page (what works without JavaScript); the script opens the panel over the fiche instead.
        Assert.Matches($"<a(?=[^>]*data-compose-open)(?=[^>]*href=\"/Documents/Annoncer/{d3}\")[^>]*>", fiche);
        Assert.Contains(closedPanel, fiche);
        Assert.Contains("data-compose-close", fiche);                          // it can be closed
        Assert.Matches("<input[^>]*name=\"FromDetails\"[^>]*value=\"True\"", fiche); // the server then knows where to come back

        // Whoever cannot publish gets neither the button nor the panel.
        var agentFiche = WebUtility.HtmlDecode(await (await agent.GetAsync($"/Documents/Details/{d3}")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Notifier par mail", agentFiche);
        Assert.DoesNotContain("ged-compose", agentFiche);

        // A wrong address sent from the fiche: the fiche comes back with the panel open and the error inside; nothing is sent.
        var consultations = await CountAsync(db => db.AuditLogs.CountAsync(a => a.TypeAction == TypeActionAudit.ConsultationDocument));
        var token = Token(fiche);
        var invalid = await editor.PostAsync("/Documents/Annoncer", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["DocumentId"] = d3.ToString(), ["FromDetails"] = "True",
            ["Recipients"] = "pas-une-adresse", ["Subject"] = "Objet", ["Body"] = "Texte"
        }));
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        var again = WebUtility.HtmlDecode(await invalid.Content.ReadAsStringAsync());
        Assert.Contains("Historique des versions", again);                      // it is the fiche, not the dedicated page
        Assert.DoesNotContain(closedPanel, again);                              // the panel is open
        Assert.Contains("pas-une-adresse", again);
        Assert.Equal(0, await CountAsync(db => db.PublicationAnnouncements.CountAsync()));
        Assert.Equal(consultations, await CountAsync(db => db.AuditLogs.CountAsync(a => a.TypeAction == TypeActionAudit.ConsultationDocument)));

        // The same error from the page reached after a publication stays on that page.
        var page = WebUtility.HtmlDecode(await (await editor.PostAsync("/Documents/Annoncer", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["DocumentId"] = d3.ToString(),
            ["Recipients"] = "pas-une-adresse", ["Subject"] = "Objet", ["Body"] = "Texte"
        }))).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Historique des versions", page);
        Assert.Matches("<h1[^>]*>Notifier par mail</h1>", page);

        // Sent from the fiche: back on the fiche, which then says the version was notified instead of offering the button.
        var sent = await editor.PostAsync("/Documents/Annoncer", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["DocumentId"] = d3.ToString(), ["FromDetails"] = "True",
            ["Recipients"] = "collegue@exemple.com", ["Subject"] = "Objet", ["Body"] = "Texte"
        }));
        Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
        Assert.EndsWith($"/Documents/Details/{d3}", sent.Headers.Location!.OriginalString, StringComparison.OrdinalIgnoreCase);
        var after = WebUtility.HtmlDecode(await (await editor.GetAsync($"/Documents/Details/{d3}")).Content.ReadAsStringAsync());
        Assert.Contains("Version déjà notifiée", after);
        Assert.DoesNotContain("data-compose-open", after);
    }

    [Theory]
    [InlineData("https://ged.banque.local/Documents/Details/1", true)]
    [InlineData("https://localhost:7097/Documents/Details/1", false)]
    [InlineData("http://127.0.0.1:5134/Documents/Details/1", false)]
    [InlineData("https://[::1]:7097/Documents/Details/1", false)]
    [InlineData("/Documents/Details/1", false)]
    [InlineData(null, false)]
    public void The_default_message_links_to_the_application_only_when_a_recipient_could_open_it(string? link, bool expected) =>
        Assert.Equal(expected, PublicationAnnouncementService.LinkCanBeOpenedByRecipients(link));

    [Fact]
    public async Task The_default_message_carries_the_link_of_the_public_address_and_no_help_text_is_left_on_the_page()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (editor, _) = await SignInAsync(RoleNames.Editeur, "AUD");

        var page = WebUtility.HtmlDecode(await (await editor.GetAsync($"/Documents/Annoncer/{data.Documents["D3"]}")).Content.ReadAsStringAsync());
        Assert.Contains($"https://ged.test/Documents/Details/{data.Documents["D3"]}", page); // the test host has a real-looking address
        Assert.DoesNotContain("une par ligne", page);                                       // the help paragraph is gone
        Assert.DoesNotContain("Chacune devra se connecter", page);
    }

    [Fact]
    public async Task The_history_lists_what_each_subject_manages_and_keeps_the_addresses_and_the_message()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (editorAud, _) = await SignInAsync(RoleNames.Editeur, "AUD");
        var (editorJur, _) = await SignInAsync(RoleNames.Editeur, "JUR");
        var (hr, _) = await SignInAsync(RoleNames.HumanResources, "DCH");
        var (admin, _) = await SignInAsync(RoleNames.AdministrateurIT, "AUD");
        var (agent, _) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var d1 = data.Documents["D1"]; // AUD, public, note de service

        var token = Token(await (await editorAud.GetAsync($"/Documents/Annoncer/{d1}")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(editorAud, token, d1, "alice@exemple.com\nbob@exemple.com", "Objet historique", "Texte historique")).StatusCode);
        var reference = await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Documents.Where(d => d.Id == d1).Select(d => d.Reference).SingleAsync());

        async Task<string> HistoryAsync(HttpClient client, string url = "/espace/notes-de-service/HistoriqueMails") =>
            WebUtility.HtmlDecode(await (await client.GetAsync(url)).Content.ReadAsStringAsync());

        // The editor of the document's direction, human resources (notes de service are theirs) and an administrator see it,
        // with the addresses and the message as they were sent.
        foreach (var client in new[] { editorAud, hr, admin })
        {
            var html = await HistoryAsync(client);
            Assert.Contains(reference, html);
            Assert.Contains("Objet historique", html);
            Assert.Contains("Texte historique", html);
            Assert.Contains("alice@exemple.com", html);
            Assert.Contains("bob@exemple.com", html);
        }

        // The delivery state of the notification is shown: the messages wait in the queue (the sender is off in this host).
        Assert.Contains("2 en attente", await HistoryAsync(editorAud));

        // A document blocked afterwards leaves the history of the editor and of human resources; the administrator keeps it.
        await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            (await db.Documents.SingleAsync(d => d.Id == d1)).EstBloque = true;
            await db.SaveChangesAsync();
            return 0;
        });
        Assert.DoesNotContain(reference, await HistoryAsync(editorAud));
        Assert.DoesNotContain(reference, await HistoryAsync(hr));
        Assert.Contains(reference, await HistoryAsync(admin));
        await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            (await db.Documents.SingleAsync(d => d.Id == d1)).EstBloque = false;
            await db.SaveChangesAsync();
            return 0;
        });

        // An editor of another direction sees it too (editors manage every direction); an agent has no access to the page.
        Assert.Contains(reference, await HistoryAsync(editorJur));
        var refused = await agent.GetAsync("/espace/notes-de-service/HistoriqueMails");
        Assert.True(refused.StatusCode == HttpStatusCode.Redirect && refused.Headers.Location!.OriginalString.Contains("AccessDenied"));

        // Each space lists its own type; the general list lists them all.
        Assert.DoesNotContain(reference, await HistoryAsync(admin, "/espace/procedures/HistoriqueMails"));
        Assert.Contains(reference, await HistoryAsync(admin, "/Documents/HistoriqueMails"));

        // The three-dots menu of the list leads there, for whoever may publish only.
        Assert.Contains("/espace/notes-de-service/HistoriqueMails", await HistoryAsync(hr, "/espace/notes-de-service"));
        Assert.Contains("Historique des notifications", await HistoryAsync(editorAud, "/espace/notes-de-service"));
        Assert.DoesNotContain("HistoriqueMails", await HistoryAsync(agent, "/espace/notes-de-service"));
    }

    [Theory]
    [InlineData("a@b.com", "a@b.com", "")]
    [InlineData("A@B.com, a@b.com;\nc@d.org  e@f.net", "a@b.com|c@d.org|e@f.net", "")]
    [InlineData("pas-une-adresse a@b.com", "a@b.com", "pas-une-adresse")]
    [InlineData("a@b", "", "a@b")]
    [InlineData("Nom <a@b.com>", "", "Nom|<a@b.com>")]
    [InlineData("\"x y\"@b.com", "", "\"x|y\"@b.com")]
    [InlineData("a@b.com\r\nBcc: pirate@exemple.com", "a@b.com|pirate@exemple.com", "Bcc:")]
    [InlineData("", "", "")]
    public void The_typed_text_is_split_into_plain_addresses_and_the_others(string typed, string valid, string invalid)
    {
        var parsed = PublicationAnnouncementService.ParseRecipients(typed);
        Assert.Equal(valid, string.Join('|', parsed.Valid));
        Assert.Equal(invalid, string.Join('|', parsed.Invalid));
    }

    [Fact]
    public async Task A_wrong_address_or_too_many_addresses_queue_nothing()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var author = await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Employes.AsNoTracking().FirstAsync());
        Task<AnnouncementOutcome> SendAsync(string recipients) => InScopeAsync(sp =>
            sp.GetRequiredService<IPublicationAnnouncementService>().SendAsync(data.Documents["D1"], "Objet", "Texte", recipients, author));

        var tooMany = string.Join(' ', Enumerable.Range(0, PublicationAnnouncementService.MaxRecipients + 1).Select(i => $"p{i}@exemple.com"));
        foreach (var recipients in new[] { "", "   ", "x@y", "a@b.com, mauvais", tooMany })
            Assert.Equal(AnnouncementOutcomeKind.Invalid, (await SendAsync(recipients)).Kind);

        Assert.Equal(0, await CountAsync(db => db.PublicationAnnouncements.CountAsync()));
        Assert.Equal(0, await CountAsync(db => db.CourrielsSortants.CountAsync()));

        // The limit itself is accepted.
        var limit = string.Join(' ', Enumerable.Range(0, PublicationAnnouncementService.MaxRecipients).Select(i => $"p{i}@exemple.com"));
        var sent = await SendAsync(limit);
        Assert.Equal(AnnouncementOutcomeKind.Sent, sent.Kind);
        Assert.Equal(PublicationAnnouncementService.MaxRecipients, sent.RecipientCount);
    }

    [Fact]
    public async Task After_a_new_version_the_pop_up_offers_to_inform_by_e_mail_and_only_once()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (hr, _) = await SignInAsync(RoleNames.HumanResources, "DCH");
        var d1 = data.Documents["D1"]; // note de service: managed by human resources

        var form = await (await hr.GetAsync($"/Documents/PublierNouvelleVersion/{d1}")).Content.ReadAsStringAsync();
        var content = new MultipartFormDataContent { { new StringContent(Token(form)), "__RequestVerificationToken" }, { new StringContent(d1.ToString()), "DocumentId" } };
        var file = new ByteArrayContent("%PDF-1.4 v2"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        content.Add(file, "Fichier", "v2.pdf");
        var published = await hr.PostAsync("/Documents/PublierNouvelleVersion", content);
        Assert.Equal(HttpStatusCode.Redirect, published.StatusCode);

        var fiche = WebUtility.HtmlDecode(await (await hr.GetAsync(published.Headers.Location)).Content.ReadAsStringAsync());
        Assert.Contains("id=\"annonce-invitation\"", fiche);
        Assert.Contains("Voulez-vous informer les personnes concernées par mail ?", fiche);
        Assert.Contains("Notifier par mail", fiche);
        Assert.Contains($"/Documents/Annoncer/{d1}", fiche);
        Assert.Contains("data-bs-dismiss=\"modal\"", fiche); // the cross

        var later = WebUtility.HtmlDecode(await (await hr.GetAsync(published.Headers.Location)).Content.ReadAsStringAsync());
        Assert.DoesNotContain("annonce-invitation", later); // shown once
    }

    [Fact]
    public async Task Two_simultaneous_sends_of_the_same_version_queue_the_messages_once()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        await fixture.CreateUserAsync($"r-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AgentBancaire, "AUD");
        var author = await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Employes.AsNoTracking().FirstAsync());

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(i => InScopeAsync(sp =>
            sp.GetRequiredService<IPublicationAnnouncementService>().SendAsync(data.Documents["D1"], "Course " + i, "Texte", "a@exemple.com b@exemple.com", author))));

        Assert.Single(outcomes, o => o.Kind == AnnouncementOutcomeKind.Sent);
        Assert.Single(outcomes, o => o.Kind == AnnouncementOutcomeKind.AlreadyAnnounced);
        var sent = outcomes.Single(o => o.Kind == AnnouncementOutcomeKind.Sent);
        Assert.Equal(sent.RecipientCount, await CountAsync(db => db.CourrielsSortants.CountAsync(c => c.Sujet.StartsWith("Course "))));
    }

    [Fact]
    public async Task Only_a_subject_who_may_edit_the_document_announces_it_and_an_archived_one_cannot_be_announced()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var d1 = data.Documents["D1"]; // AUD, public, note de service

        var (agent, _) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var refused = await agent.GetAsync($"/Documents/Annoncer/{d1}");
        Assert.True(refused.StatusCode == HttpStatusCode.Redirect && refused.Headers.Location!.OriginalString.Contains("AccessDenied"));

        var (editorJur, _) = await SignInAsync(RoleNames.Editeur, "JUR");
        Assert.Equal(HttpStatusCode.OK, (await editorJur.GetAsync($"/Documents/Annoncer/{d1}")).StatusCode); // an editor notifies any document they may see

        var (hr, _) = await SignInAsync(RoleNames.HumanResources, "DCH");
        Assert.Equal(HttpStatusCode.OK, (await hr.GetAsync($"/Documents/Annoncer/{d1}")).StatusCode); // notes de service: managed by RH

        var (admin, _) = await SignInAsync(RoleNames.AdministrateurIT, "AUD");
        var archived = WebUtility.HtmlDecode(await (await admin.GetAsync($"/Documents/Annoncer/{data.Documents["D7"]}")).Content.ReadAsStringAsync());
        Assert.Contains("archivé : il ne peut pas être notifié", archived);
        Assert.DoesNotContain("name=\"Recipients\"", archived);
        var token = Token(WebUtility.HtmlDecode(await (await admin.GetAsync($"/Documents/Annoncer/{data.Documents["D1"]}")).Content.ReadAsStringAsync()));
        await PostAsync(admin, token, data.Documents["D7"], "a@exemple.com");
        Assert.Equal(0, await CountAsync(db => db.PublicationAnnouncements.CountAsync()));
    }

    [Fact]
    public async Task A_new_version_can_be_announced_again()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var author = await InScopeAsync(sp => sp.GetRequiredService<ApplicationDbContext>().Employes.AsNoTracking().FirstAsync());
        Task<AnnouncementOutcome> SendAsync(string subject) => InScopeAsync(sp =>
            sp.GetRequiredService<IPublicationAnnouncementService>().SendAsync(data.Documents["D9"], subject, "Texte", "a@exemple.com", author));

        Assert.Equal(AnnouncementOutcomeKind.Sent, (await SendAsync("v1")).Kind);
        await InScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ApplicationDbContext>();
            var v1 = await db.Versions.SingleAsync(v => v.DocumentId == data.Documents["D9"]);
            v1.EstActive = false;
            db.Versions.Add(new VersionDocument
            {
                DocumentId = v1.DocumentId, NumeroVersion = 2, EstActive = true, DateDebutValidite = DateTime.Now, CheminFichier = v1.CheminFichier
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var second = await SendAsync("v2");
        Assert.Equal(AnnouncementOutcomeKind.Sent, second.Kind);
        Assert.Equal(2, await CountAsync(db => db.PublicationAnnouncements.CountAsync()));
    }

    [Theory]
    [InlineData("Objet\r\nBcc: pirate@exemple.com", "Objet Bcc: pirate@exemple.com")]
    [InlineData("  Objet \t avec\u0007 contrôle ", "Objet avec contrôle")]
    public void A_subject_never_keeps_a_line_break_or_a_control_character(string raw, string expected) =>
        Assert.Equal(expected, PublicationAnnouncementService.Clean(raw, PublicationAnnouncementService.SubjectMaxLength, singleLine: true));
}
