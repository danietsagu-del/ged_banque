using System.Net;
using System.Text;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Services.Compliance;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The « Conformité » page of the IT administrator: the four reports over a period, their CSV exports, who may open them, and the
/// audit lines they leave. The clock is the host's fake one, frozen unless a test advances it.
/// </summary>
public sealed class ComplianceReportTests
{
    private static DateTime Now(IsolatedHost host) => host.Factory.Clock.GetLocalNow().DateTime;

    private static async Task<(AccessSubject Subject, string Email)> PersonAsync(IsolatedHost host, string role, string direction = "AUD")
    {
        // A distinctive address: no report may ever show it.
        var email = $"zz-secret-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await GedFixture.CreateUserAsync(host.Services, email, role, direction);
        using var scope = host.Services.CreateScope();
        return ((await scope.ServiceProvider.GetRequiredService<IAccessSubjectLoader>().LoadAsync(userId))!, email);
    }

    private static async Task<HttpClient> SignInAsync(IsolatedHost host, string email)
    {
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<T> WithServiceAsync<T>(IsolatedHost host, Func<IServiceProvider, Task<T>> action)
    {
        using var scope = host.Services.CreateScope();
        return await action(scope.ServiceProvider);
    }

    private static async Task AddAuditAsync(IsolatedHost host, DateTime at, TypeActionAudit type, ResultatAudit result = ResultatAudit.Succes)
    {
        await using var db = host.NewContext();
        db.AuditLogs.Add(new AuditLog { DateHeure = at, Acteur = "Test", TypeAction = type, Cible = "x", Details = "d", Resultat = result });
        await db.SaveChangesAsync();
    }

    private static Task<int> CountAuditAsync(IsolatedHost host, TypeActionAudit type) =>
        host.ScalarAsync<int>($"SELECT COUNT(*) FROM AuditLogs WHERE TypeAction = {(int)type}");

    private static string FileName(HttpResponseMessage response) =>
        (response.Content.Headers.ContentDisposition!.FileName ?? response.Content.Headers.ContentDisposition.FileNameStar)!.Trim('"');

    // --- who may open it -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Only_the_administrator_opens_the_page_and_the_export()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (_, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);

        foreach (var role in new[] { RoleNames.AgentBancaire, RoleNames.Editeur, RoleNames.HumanResources })
        {
            var (_, email) = await PersonAsync(host, role);
            var client = await SignInAsync(host, email);
            foreach (var url in new[] { "/Conformite", "/Conformite/Csv?rapport=acces" })
            {
                var response = await client.GetAsync(url);
                Assert.True(response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location!.OriginalString.Contains("AccessDenied"),
                    $"{role} on {url}: {(int)response.StatusCode}");
            }
        }
        Assert.Equal(0, await CountAuditAsync(host, TypeActionAudit.ComplianceReportViewed)); // refused: nothing viewed, nothing audited
        Assert.Equal(0, await CountAuditAsync(host, TypeActionAudit.ExportationListe));

        var admin = await SignInAsync(host, adminEmail);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Conformite")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Conformite/Csv?rapport=acces")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Conformite?rapport=journal")).StatusCode);
    }

    // --- the page ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_page_has_its_tabs_its_form_its_export_link_its_caption_and_an_empty_state_and_lists_no_address()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (_, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var admin = await SignInAsync(host, adminEmail);
        var now = Now(host);
        var today = now.Date;
        var from = today.AddDays(-29).ToString("yyyy-MM-dd");
        var to = today.ToString("yyyy-MM-dd");

        var page = WebUtility.HtmlDecode(await admin.GetStringAsync("/Conformite?rapport=acces"));

        Assert.Contains("Aucune demande n'attend depuis plus de 5 jours.", page); // the empty state
        Assert.Matches("<a class=\"nav-link active\" aria-current=\"page\"[^>]*>\\s*Demandes d'accès\\s*</a>", page.Replace("\r", "").Replace("\n", " "));
        foreach (var tab in new[] { "rapport=acces", "rapport=journal" })
            Assert.Contains(tab, page);
        Assert.Contains("<label class=\"form-label\" for=\"du\">Du</label>", page);
        Assert.Contains("<label class=\"form-label\" for=\"au\">Au</label>", page);
        Assert.Contains($"name=\"du\" value=\"{from}\" max=\"{to}\"", page);   // a date input never offers a day after today
        Assert.DoesNotContain("aria-invalid", page);
        Assert.Contains($"name=\"au\" value=\"{to}\"", page);
        Assert.Contains($"/Conformite/Csv?du={from}&au={to}&rapport=acces", page);
        Assert.Contains("Exporter en CSV", page);
        Assert.DoesNotContain("zz-secret", page);

        // No report named, or an unknown one, is the default report: the access requests.
        Assert.Contains("Aucune demande n'attend depuis plus de 5 jours.", WebUtility.HtmlDecode(await admin.GetStringAsync("/Conformite")));
        Assert.Contains("Aucune demande n'attend depuis plus de 5 jours.", WebUtility.HtmlDecode(await admin.GetStringAsync("/Conformite?rapport=nimporte")));
        Assert.DoesNotContain("rapport=lecture", page);
        Assert.DoesNotContain("rapport=revues", page);

        // With rows: a table with its caption.
        var doc = await PublishedDocuments.CreateAsync(host, "Archive", "AUD");
        var (requester, _) = await PersonAsync(host, RoleNames.AgentBancaire);
        await AddRequestAsync(host, doc.DocumentId, requester.EmployeId!.Value, 9200, StatutDemandeAcces.EnAttente, now.AddDays(-8), null);
        var access = WebUtility.HtmlDecode(await admin.GetStringAsync("/Conformite?rapport=acces"));
        Assert.Contains("<caption class=\"caption-top\">Demandes encore en attente depuis plus de 5 jours, quelle que soit la période.</caption>", access);
    }

    [Fact]
    public async Task An_invalid_period_shows_its_error_and_the_default_report_with_a_200()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (_, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var admin = await SignInAsync(host, adminEmail);
        var today = Now(host).Date;

        foreach (var (query, message) in new[]
                 {
                     ("du=2026-11-10&au=2026-11-01", "La date de début doit précéder la date de fin."),
                     ($"au={today.AddDays(1):yyyy-MM-dd}", "La date de fin ne peut pas être dans le futur."),
                     ($"du={today.AddDays(-366):yyyy-MM-dd}&au={today:yyyy-MM-dd}", "La période ne peut pas dépasser 366 jours."),
                     ("du=hier", "Les dates doivent être au format jj/mm/aaaa.")
                 })
        {
            var response = await admin.GetAsync($"/Conformite?rapport=journal&{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var page = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains(message, page);
            Assert.Contains($"du {today.AddDays(-29):dd/MM/yyyy} au {today:dd/MM/yyyy}", page); // the default period's report
            Assert.Contains("id=\"periodError\"", page);
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, "aria-invalid=\"true\"").Count);          // both date inputs
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(page, "aria-describedby=\"periodError\"").Count);
        }

        // The export of a refused period goes back to the page, which says why; nothing is exported.
        var csv = await admin.GetAsync("/Conformite/Csv?rapport=journal&du=2026-11-10&au=2026-11-01");
        Assert.Equal(HttpStatusCode.Redirect, csv.StatusCode);
        Assert.StartsWith("/Conformite?", csv.Headers.Location!.OriginalString);
        Assert.Equal(0, await CountAuditAsync(host, TypeActionAudit.ExportationListe));
    }

    [Fact]
    public async Task Viewing_a_report_writes_audit_line_45_with_its_label_and_is_mirrored()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (_, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var admin = await SignInAsync(host, adminEmail);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Conformite?rapport=acces")).StatusCode);

        Assert.Equal(45, (int)TypeActionAudit.ComplianceReportViewed);
        Assert.True(AuditMirror.IsMirrored(TypeActionAudit.ComplianceReportViewed));
        await using var db = host.NewContext();
        var line = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.TypeAction == TypeActionAudit.ComplianceReportViewed);
        Assert.Equal("Conformité : Demandes d'accès", line.Cible);
        Assert.Contains("période du", line.Details);
        Assert.Equal(ResultatAudit.Succes, line.Resultat);
        Assert.NotEqual("Inconnu", line.Acteur);

        Assert.Equal("Consultation d'un rapport de conformité", AuditLabels.For(TypeActionAudit.ComplianceReportViewed));
        Assert.Contains("Consultation d'un rapport de conformité", WebUtility.HtmlDecode(await admin.GetStringAsync("/AuditLog")));
    }

    private static async Task AddRequestAsync(IsolatedHost host, Guid documentId, Guid requesterId, int number, StatutDemandeAcces status,
        DateTime requestedAt, DateTime? treatedAt, Guid? decidedBy = null)
    {
        await using var db = host.NewContext();
        db.DemandesAcces.Add(new DemandeAccesDocument
        {
            DocumentId = documentId, DemandeurId = requesterId, Numero = number, Statut = status, DateDemande = requestedAt,
            DateTraitement = treatedAt, TraiteParId = decidedBy, Motif = "Besoin d'un contrôle"
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task The_access_report_counts_by_status_gives_median_and_maximum_and_lists_the_stale_pending_ones()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var now = Now(host);
        var doc = await PublishedDocuments.CreateAsync(host, "Archive demandée", "AUD");
        var (requester, requesterEmail) = await PersonAsync(host, RoleNames.AgentBancaire, "JUR");
        var (admin, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var requesterId = requester.EmployeId!.Value;
        await host.ScalarAsync<int>($"UPDATE Employes SET Prenom = N'Camille', Nom = N'Demandeur' WHERE Id = '{requesterId}'; SELECT 1");
        var jur = await host.ScalarAsync<string>("SELECT Nom FROM Directions WHERE Code = N'JUR'");
        var aud = await host.ScalarAsync<string>("SELECT Nom FROM Directions WHERE Code = N'AUD'");

        await AddRequestAsync(host, doc.DocumentId, requesterId, 9001, StatutDemandeAcces.Acceptee, now.AddDays(-10), now.AddDays(-10).AddHours(2), admin.EmployeId);
        await AddRequestAsync(host, doc.DocumentId, requesterId, 9002, StatutDemandeAcces.Acceptee, now.AddDays(-9), now.AddDays(-9).AddHours(10), admin.EmployeId);
        await AddRequestAsync(host, doc.DocumentId, requesterId, 9003, StatutDemandeAcces.Refusee, now.AddDays(-8), now.AddDays(-8).AddHours(5), admin.EmployeId);
        await AddRequestAsync(host, doc.DocumentId, requesterId, 9012, StatutDemandeAcces.Refusee, now.AddDays(-6), now.AddDays(-6).AddHours(3), null); // an administrator WITHOUT an Employe refuses in 3 h: TraiteParId is null, it is still a human decision
        // Closed by the SYSTEM through the real lifecycle (a document blocked): a refusal 20 days (480 h) after the request, with its audit line.
        var closedDoc = await PublishedDocuments.CreateAsync(host, "Fermeture automatique", "AUD");
        await AddRequestAsync(host, closedDoc.DocumentId, requesterId, 9011, StatutDemandeAcces.EnAttente, now.AddDays(-20), null);
        await WithServiceAsync(host, async sp =>
        {
            Assert.Equal(1, await sp.GetRequiredService<IAccessRequestLifecycle>().CloseForDocumentAsync(closedDoc.DocumentId, "Document bloqué"));
            return 0;
        });
        Assert.Equal(StatutDemandeAcces.Refusee, (StatutDemandeAcces)await host.ScalarAsync<int>("SELECT Statut FROM DemandesAcces WHERE Numero = 9011"));
        // The audit line is what identifies the closure: its details start with the prefix the report matches.
        Assert.StartsWith($"{AccessRequestReport.AutoClosedDetailsPrefix}9011 (",
            await host.ScalarAsync<string>($"SELECT Details FROM AuditLogs WHERE TypeAction = {(int)TypeActionAudit.RequestAutoClosed}"));
        await AddRequestAsync(host, doc.DocumentId, requesterId, 9004, StatutDemandeAcces.Revoquee, now.AddDays(-7), now.AddDays(-1), admin.EmployeId);
        // One pending request per document and person (a unique index): each pending request has its own document.
        async Task<(Guid Id, string Reference)> OwnDocumentAsync(string title)
        {
            var own = await PublishedDocuments.CreateAsync(host, title, "AUD");
            return (own.DocumentId, await host.ScalarAsync<string>($"SELECT Reference FROM Documents WHERE Id = '{own.DocumentId}'"));
        }
        var four = await OwnDocumentAsync("Attente 4 jours");
        var six = await OwnDocumentAsync("Attente 6 jours");
        var justOver = await OwnDocumentAsync("Attente un peu plus de 5 jours");
        var exactly = await OwnDocumentAsync("Attente 5 jours pile");
        var old = await OwnDocumentAsync("Attente 60 jours");
        await AddRequestAsync(host, four.Id, requesterId, 9005, StatutDemandeAcces.EnAttente, now.AddDays(-4), null);              // 4 days: not stale
        await AddRequestAsync(host, six.Id, requesterId, 9006, StatutDemandeAcces.EnAttente, now.AddDays(-6), null);               // 6 days: stale
        await AddRequestAsync(host, justOver.Id, requesterId, 9007, StatutDemandeAcces.EnAttente, now.AddDays(-5).AddMinutes(-1), null); // just over 5 days
        await AddRequestAsync(host, exactly.Id, requesterId, 9008, StatutDemandeAcces.EnAttente, now.AddDays(-5), null);           // exactly 5 days: not "older than"
        await AddRequestAsync(host, old.Id, requesterId, 9009, StatutDemandeAcces.EnAttente, now.AddDays(-90), null);              // 90 days old: outside the period, still in the backlog
        await AddRequestAsync(host, doc.DocumentId, requesterId, 9010, StatutDemandeAcces.Acceptee, now.AddDays(-60), now.AddDays(-60).AddHours(900), admin.EmployeId); // outside the period

        var report = await WithServiceAsync(host, sp => sp.GetRequiredService<IAccessRequestReport>().BuildAsync(admin, ReportPeriod.Default(now)));

        Assert.Equal(4, report.Pending);
        Assert.Equal(2, report.Accepted);
        Assert.Equal(2, report.Refused);       // refused by a person
        Assert.Equal(1, report.AutoClosed);    // refused by the system: counted apart
        Assert.Equal(1, report.Revoked);
        Assert.Equal(10, report.Total);
        // 2 h, 3 h (an administrator without an Employe), 5 h, 10 h: an even count, the median is the mean of the two middle values;
        // the revoked, the pending and the system-closed (480 h) ones are not treatment times.
        Assert.Equal(4.0, report.MedianHours!.Value, 6);
        Assert.Equal(10.0, report.MaxHours!.Value, 6);
        Assert.Contains(report.Figures, f => f.Label == "Refusées" && f.Value == "2");
        Assert.Contains(report.Figures, f => f.Label == "Fermées automatiquement (compte désactivé ou document bloqué)" && f.Value == "1");
        // The backlog ignores the period: the 90-day-old request shows with the default 30-day period. Oldest first; 4 days and exactly 5 days left out.
        Assert.Equal(new[] { 9009, 9006, 9007 }, report.Stale.Select(s => s.Number).ToList());
        Assert.Equal(90, report.Stale[0].AgeDays);
        Assert.Equal(6, report.Stale[1].AgeDays);
        Assert.Equal(5, report.Stale[2].AgeDays);
        Assert.All(report.Stale, s => Assert.Equal("Camille Demandeur", s.Requester));
        Assert.Equal(new[] { old.Reference, six.Reference, justOver.Reference }, report.Stale.Select(s => s.DocumentReference).ToList());
        Assert.All(report.Stale, s => Assert.Equal(jur, s.RequesterDirection));   // the requester's direction (JUR)...
        Assert.All(report.Stale, s => Assert.Equal(aud, s.DocumentDirection));     // ...and the document's (AUD)
        Assert.Equal(["Numéro", "Document", "Demandeur", "Direction du demandeur", "Direction du document", "Déposée le", "Âge (jours)"], report.Table.Headers);
        Assert.Equal("Demande_9009", report.Table.Rows[0][0]);
        Assert.Equal(jur, report.Table.Rows[0][3]);
        Assert.Equal(aud, report.Table.Rows[0][4]);
        Assert.Equal("90", report.Table.Rows[0][6]);
        Assert.Equal("Demandes encore en attente depuis plus de 5 jours, quelle que soit la période.", report.Caption);

        // A period with no request: no figure to compute, said so, never a zero that looks like a delay.
        var empty = await WithServiceAsync(host, sp => sp.GetRequiredService<IAccessRequestReport>()
            .BuildAsync(admin, new ReportPeriod(now.Date.AddDays(-300), now.Date.AddDays(-200))));
        Assert.Null(empty.MedianHours);
        Assert.Null(empty.MaxHours);
        Assert.Equal(0, empty.Total);

        // The page carries the requester's name and never an address.
        var page = WebUtility.HtmlDecode(await (await SignInAsync(host, adminEmail)).GetStringAsync("/Conformite?rapport=acces"));
        Assert.Contains("Camille Demandeur", page);
        Assert.Contains("Demande_9006", page);
        Assert.Contains("Demande_9009", page);
        Assert.DoesNotContain("Demande_9005", page);
        Assert.Contains("Demandes encore en attente depuis plus de 5 jours, quelle que soit la période.", page);
        Assert.Contains("Direction du demandeur", page);
        Assert.Contains("Direction du document", page);
        Assert.Contains("Fermées automatiquement (compte désactivé ou document bloqué)", page);

        // The export carries the same sentence, the backlog row and both directions.
        var csvLines = Encoding.UTF8.GetString(await (await SignInAsync(host, adminEmail)).GetByteArrayAsync("/Conformite/Csv?rapport=acces")).Split("\r\n");
        Assert.Contains("Demandes encore en attente depuis plus de 5 jours, quelle que soit la période.", csvLines);
        Assert.Contains("Fermées automatiquement (compte désactivé ou document bloqué);1", csvLines);
        Assert.Contains("Refusées;2", csvLines);
        Assert.Contains("Délai de traitement médian (heures);4,0", csvLines);
        Assert.Contains("Délai de traitement maximal (heures);10,0", csvLines);
        Assert.Contains("Numéro;Document;Demandeur;Direction du demandeur;Direction du document;Déposée le;Âge (jours)", csvLines);
        Assert.Contains(csvLines, l => l.StartsWith("Demande_9009;") && l.Contains($";{jur};{aud};") && l.EndsWith(";90"));
        Assert.DoesNotContain(requesterEmail, page);
        Assert.DoesNotContain("zz-secret", page);
    }

    [Fact]
    public async Task The_whole_last_day_counts_for_the_access_report()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var today = Now(host).Date;
        var (admin, _) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var (requester, _) = await PersonAsync(host, RoleNames.AgentBancaire);
        var doc = await PublishedDocuments.CreateAsync(host, "Fin de période", "AUD");
        var period = new ReportPeriod(today.AddDays(-10), today.AddDays(-5));
        var lastDay = period.To;

        await AddRequestAsync(host, doc.DocumentId, requester.EmployeId!.Value, 9301, StatutDemandeAcces.Acceptee, lastDay.AddHours(23).AddMinutes(59), lastDay.AddDays(1).AddHours(1), admin.EmployeId); // 23:59 of the last day: counts
        await AddRequestAsync(host, doc.DocumentId, requester.EmployeId!.Value, 9302, StatutDemandeAcces.Acceptee, lastDay.AddDays(1), lastDay.AddDays(1).AddHours(1), admin.EmployeId);       // 00:00 the day after: outside
        await AddRequestAsync(host, doc.DocumentId, requester.EmployeId!.Value, 9303, StatutDemandeAcces.Acceptee, period.From.AddSeconds(-1), period.From.AddHours(1), admin.EmployeId);     // one second before: outside
        await AddRequestAsync(host, doc.DocumentId, requester.EmployeId!.Value, 9304, StatutDemandeAcces.Acceptee, period.From, period.From.AddHours(1), admin.EmployeId);                    // midnight of the first day: counts

        var access = await WithServiceAsync(host, sp => sp.GetRequiredService<IAccessRequestReport>().BuildAsync(admin, period));

        Assert.Equal(2, access.Accepted);
        Assert.Equal(2, access.Total);
    }

    [Fact]
    public void Every_audit_action_has_its_own_french_label_that_is_not_its_identifier()
    {
        foreach (var type in Enum.GetValues<TypeActionAudit>())
        {
            var label = AuditLabels.For(type);
            Assert.False(string.IsNullOrWhiteSpace(label), $"{type} has no label");
            if (type != TypeActionAudit.Connexion) Assert.NotEqual(type.ToString(), label); // "Connexion" is already the French word
        }
        // Existing labels did not move.
        Assert.Equal("Connexion échouée", AuditLabels.For(TypeActionAudit.ConnexionEchouee));
        Assert.Equal("Double authentification activée ou codes renouvelés", AuditLabels.For(TypeActionAudit.MfaEnrolled));
        Assert.Equal("Mot de passe défini", AuditLabels.For(TypeActionAudit.PasswordResetCompleted));
    }

    [Fact]
    public void The_median_of_an_even_count_is_the_mean_of_the_two_middle_values_and_none_is_null()
    {
        Assert.Null(AccessRequestReport.Median([]));
        Assert.Equal(7.0, AccessRequestReport.Median([7.0]));
        Assert.Equal(5.0, AccessRequestReport.Median([10.0, 2.0, 5.0]));
        Assert.Equal(3.5, AccessRequestReport.Median([4.0, 1.0, 9.0, 3.0]));
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void A_pending_request_is_stale_only_after_more_than_five_days(int days, bool stale) =>
        Assert.Equal(stale, AccessRequestReport.IsStale(new DateTime(2026, 11, 20).AddDays(-days), new DateTime(2026, 11, 20)));

    // --- audit summary -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_audit_summary_counts_actions_failures_and_the_anomalies_split_resolved_and_not()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var today = Now(host).Date;
        var (admin, _) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var (editor, _) = await PersonAsync(host, RoleNames.Editeur);
        var period = new ReportPeriod(today.AddDays(-10), today.AddDays(-5)); // a past period: only the lines seeded here fall in it
        var lastDay = today.AddDays(-5);

        await AddAuditAsync(host, period.From.AddHours(8), TypeActionAudit.Connexion);
        await AddAuditAsync(host, lastDay.AddHours(23).AddMinutes(59), TypeActionAudit.Connexion);               // 23:59 of the last day counts
        await AddAuditAsync(host, lastDay.AddDays(1), TypeActionAudit.Connexion);                                // midnight after: outside
        await AddAuditAsync(host, period.From.AddSeconds(-1), TypeActionAudit.Connexion);                        // one second before: outside
        await AddAuditAsync(host, period.From.AddHours(9), TypeActionAudit.ConnexionEchouee, ResultatAudit.Echec);
        await AddAuditAsync(host, period.From.AddHours(10), TypeActionAudit.ConnexionEchouee, ResultatAudit.Echec);
        await AddAuditAsync(host, period.From.AddHours(11), TypeActionAudit.PublicationVersion);

        await using (var db = host.NewContext())
        {
            db.AnomaliesLog.AddRange(
                new AnomalieLog { Description = "a", DateHeure = period.From.AddHours(1), TypeAnomalie = TypeAnomalie.AccesNonAutorise, EstResolue = true },
                new AnomalieLog { Description = "b", DateHeure = period.From.AddHours(2), TypeAnomalie = TypeAnomalie.AccesNonAutorise, EstResolue = false },
                new AnomalieLog { Description = "c", DateHeure = period.From.AddHours(3), TypeAnomalie = TypeAnomalie.AccesNonAutorise, EstResolue = false },
                new AnomalieLog { Description = "d", DateHeure = lastDay.AddHours(23).AddMinutes(59), TypeAnomalie = TypeAnomalie.FichierInterdit, EstResolue = true },
                new AnomalieLog { Description = "e", DateHeure = lastDay.AddDays(1), TypeAnomalie = TypeAnomalie.FichierInterdit, EstResolue = false }); // outside
            await db.SaveChangesAsync();
        }

        var report = await WithServiceAsync(host, sp => sp.GetRequiredService<IAuditSummaryReport>().BuildAsync(admin, period));

        Assert.Equal(5, report.TotalActions);
        Assert.Equal(2, report.Failures);
        Assert.Equal(2, report.Actions.Single(a => a.Type == TypeActionAudit.Connexion).Count);
        Assert.Equal(2, report.Actions.Single(a => a.Type == TypeActionAudit.ConnexionEchouee).Count);
        Assert.Equal("Connexion échouée", report.Actions.Single(a => a.Type == TypeActionAudit.ConnexionEchouee).Label);
        Assert.Equal(1, report.Actions.Single(a => a.Type == TypeActionAudit.PublicationVersion).Count);
        var access = report.Anomalies.Single(a => a.Type == TypeAnomalie.AccesNonAutorise);
        Assert.Equal((1, 2, 3), (access.Resolved, access.Unresolved, access.Total));
        var forbidden = report.Anomalies.Single(a => a.Type == TypeAnomalie.FichierInterdit);
        Assert.Equal((1, 0), (forbidden.Resolved, forbidden.Unresolved));
        Assert.Equal(2, report.UnresolvedAnomalies);
        Assert.Equal(TypeAnomalie.AccesNonAutorise, report.Anomalies[0].Type); // the biggest first

        // Not for anybody else: an editor gets nothing.
        var denied = await WithServiceAsync(host, sp => sp.GetRequiredService<IAuditSummaryReport>().BuildAsync(editor, period));
        Assert.Empty(denied.Actions);
        Assert.Empty(denied.Anomalies);
        Assert.Equal(0, denied.Failures);
    }

    // --- the export ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_csv_has_a_bom_a_header_neutralised_cells_its_file_name_and_audits_the_export()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var (_, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var admin = await SignInAsync(host, adminEmail);
        var doc = await PublishedDocuments.CreateAsync(host, "=1+1;pirate", "AUD");
        var (requester, _) = await PersonAsync(host, RoleNames.AgentBancaire);
        var today = Now(host).Date;
        await AddRequestAsync(host, doc.DocumentId, requester.EmployeId!.Value, 9400, StatutDemandeAcces.EnAttente, new DateTime(2026, 1, 10), null);

        var response = await admin.GetAsync("/Conformite/Csv?rapport=acces&du=2026-01-01&au=2026-01-31");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        // The file is named after the report and the period.
        Assert.Equal("conformite-acces-2026-01-01-2026-01-31.csv", FileName(response));

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.None);
        Assert.Equal("Indicateur;Valeur", lines[0]);
        Assert.Equal("Rapport;Demandes d'accès", lines[1]);
        Assert.Equal($"Généré le;{Now(host):dd/MM/yyyy HH:mm}", lines[2]);
        Assert.Equal("Période;du 01/01/2026 au 31/01/2026", lines[3]);
        Assert.DoesNotContain("zz-secret", string.Join("\n", lines)); // no e-mail address

        // The export audit line carries the period; an export does not write the viewing line.
        await using var db = host.NewContext();
        var export = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.TypeAction == TypeActionAudit.ExportationListe);
        Assert.Equal("Conformité : Demandes d'accès", export.Cible);
        Assert.Equal("Export du rapport, période du 01/01/2026 au 31/01/2026.", export.Details);
        Assert.Equal(0, await CountAuditAsync(host, TypeActionAudit.ComplianceReportViewed));

        // Default period: the file name comes from the clock.
        var other = await admin.GetAsync("/Conformite/Csv?rapport=journal");
        Assert.Equal($"conformite-journal-{today.AddDays(-29):yyyy-MM-dd}-{today:yyyy-MM-dd}.csv", FileName(other));
        var journalExport = await db.AuditLogs.AsNoTracking().SingleAsync(a => a.TypeAction == TypeActionAudit.ExportationListe && a.Cible == "Conformité : Journal");
        Assert.Equal("Export du rapport, période " + ReportPeriod.Default(Now(host)).Label + ".", journalExport.Details);
        var otherLines = Encoding.UTF8.GetString((await other.Content.ReadAsByteArrayAsync())[3..]).Split("\r\n");
        Assert.Equal("Période;" + ReportPeriod.Default(Now(host)).Label, otherLines[3]);
        Assert.Equal($"Généré le;{Now(host):dd/MM/yyyy HH:mm}", otherLines[2]);

        Assert.Equal(2, await CountAuditAsync(host, TypeActionAudit.ExportationListe));
    }

    [Fact]
    public async Task No_report_page_or_export_shows_an_email_address()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var now = Now(host);
        var (_, adminEmail) = await PersonAsync(host, RoleNames.AdministrateurIT);
        var (requester, requesterEmail) = await PersonAsync(host, RoleNames.AgentBancaire);
        var archived = await PublishedDocuments.CreateAsync(host, "Demande secrète", "AUD");
        await AddRequestAsync(host, archived.DocumentId, requester.EmployeId!.Value, 9100, StatutDemandeAcces.EnAttente, now.AddDays(-9), null);
        await AddAuditAsync(host, now.AddDays(-1), TypeActionAudit.Connexion);
        var client = await SignInAsync(host, adminEmail);

        foreach (var report in new[] { "acces", "journal" })
        {
            var page = WebUtility.HtmlDecode(await client.GetStringAsync($"/Conformite?rapport={report}"));
            Assert.DoesNotContain("zz-secret", page);
            Assert.DoesNotContain(requesterEmail, page);
            var csv = Encoding.UTF8.GetString(await client.GetByteArrayAsync($"/Conformite/Csv?rapport={report}"));
            Assert.DoesNotContain("zz-secret", csv);
            Assert.DoesNotContain("@", csv);
        }
    }
}
