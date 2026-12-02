using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Final validation after the interface and notification changes: what no earlier test covered.</summary>
[Collection(GedCollection.Name)]
public sealed class FinalValidationTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> LoggedInAsync(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> TokenAsync(HttpClient client, string url = "/Direction/Create")
    {
        var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
        return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string token, params (string Key, string Value)[] fields)
    {
        var data = fields.ToDictionary(f => f.Key, f => f.Value);
        data["__RequestVerificationToken"] = token;
        return client.PostAsync(url, new FormUrlEncodedContent(data));
    }

    private async Task<T> InDbAsync<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = await action(db);
        await db.SaveChangesAsync();
        return result;
    }

    // ---- Document types: the three removed fields keep their stored values on edit and take defaults on creation ----

    [Fact]
    public async Task Editing_a_document_type_keeps_its_labels_and_icon_and_the_forms_no_longer_offer_them()
    {
        var admin = await LoggedInAsync(RoleNames.AdministrateurIT);
        var id = await InDbAsync(async db =>
        {
            var type = new TypeDocument
            {
                Nom = "Circulaires", CodeReference = "CIR", Description = "d", Slug = "circulaires", EstEspaceDedie = true,
                LibellePluriel = "Les circulaires", LibelleCreation = "Nouvelle circulaire", Icone = "bi-megaphone"
            };
            db.TypesDocument.Add(type);
            return await Task.FromResult(type.Id);
        });

        var pagesChecked = 0;
        foreach (var page in new[] { "/TypeDocument/Create", $"/TypeDocument/Edit/{id}", $"/TypeDocument/Edit?id={id}" })
        {
            var response = await admin.GetAsync(page);
            if (response.StatusCode != HttpStatusCode.OK) continue;
            pagesChecked++;
            var html = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("LibellePluriel", html);
            Assert.DoesNotContain("LibelleCreation", html);
            Assert.DoesNotContain("name=\"Icone\"", html);
            Assert.DoesNotContain("Crée une page complète", html);
        }

        Assert.True(pagesChecked >= 2, "both the create and the edit page must have been checked");

        var token = await TokenAsync(admin);
        var edit = await PostAsync(admin, "/TypeDocument/Edit", token,
            ("Id", id.ToString()), ("Nom", "Circulaires internes"), ("CodeReference", "CIR"), ("Description", "nouvelle"), ("EstEspaceDedie", "true"));
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);

        var after = await InDbAsync(db => db.TypesDocument.AsNoTracking().SingleAsync(t => t.Id == id));
        Assert.Equal("Circulaires internes", after.Nom);   // the edit did apply
        Assert.Equal("Les circulaires", after.LibellePluriel);
        Assert.Equal("Nouvelle circulaire", after.LibelleCreation);
        Assert.Equal("bi-megaphone", after.Icone);
    }

    [Fact]
    public async Task A_new_document_type_gets_the_default_label_button_and_icon_and_appears_in_the_menu_under_its_name()
    {
        var admin = await LoggedInAsync(RoleNames.AdministrateurIT);
        var token = await TokenAsync(admin);

        var create = await PostAsync(admin, "/TypeDocument/Create", token,
            ("Nom", "Contrats de prêt"), ("CodeReference", "CDP"), ("Description", "d"), ("EstEspaceDedie", "true"));
        Assert.Equal(HttpStatusCode.Redirect, create.StatusCode);

        var type = await InDbAsync(db => db.TypesDocument.AsNoTracking().SingleAsync(t => t.CodeReference == "CDP"));
        Assert.Null(type.LibellePluriel);
        Assert.Null(type.LibelleCreation);
        Assert.Equal("bi-folder", type.Icone);

        var home = WebUtility.HtmlDecode(await (await admin.GetAsync("/Documents")).Content.ReadAsStringAsync());
        Assert.Contains($"/espace/{type.Slug}", home);
        Assert.Contains("Contrats de prêt", home);                       // the menu falls back to the type's name
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/espace/{type.Slug}")).StatusCode);
    }

    // ---- Notifications: marking one as read keeps the page being read ----

    [Fact]
    public async Task Marking_a_notification_as_read_returns_to_the_same_page()
    {
        var email = $"reader-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, RoleNames.AgentBancaire);
        var employee = await InDbAsync(db => db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync());
        var target = await InDbAsync(async db =>
        {
            var all = Enumerable.Range(0, 120).Select(i => new Notification
            {
                DestinataireId = employee, Type = TypeNotification.DemandeAccesAcceptee, Titre = $"n-{i:000}", Message = "m"
            }).ToList();
            db.Notifications.AddRange(all);
            return await Task.FromResult(all[^1].Id);
        });

        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var page3 = await client.GetAsync("/Notifications?page=3");
        var html = await page3.Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.Contains("Page 3 / 3", html);

        // The button of the page being read carries the page number.
        var form = Regex.Match(html, "action=\"([^\"]*MarquerLue[^\"]*)\"");
        Assert.True(form.Success);
        Assert.Contains("page=3", WebUtility.HtmlDecode(form.Groups[1].Value));

        var response = await PostAsync(client, WebUtility.HtmlDecode(form.Groups[1].Value), token);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("page=3", response.Headers.Location!.OriginalString);
        Assert.NotEqual(Guid.Empty, target);
    }

    [Fact]
    public async Task Mark_all_as_read_clears_every_page_and_an_absurd_page_number_is_harmless()
    {
        var email = $"all-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, RoleNames.AgentBancaire);
        var employee = await InDbAsync(db => db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync());
        await InDbAsync(async db =>
        {
            db.Notifications.AddRange(Enumerable.Range(0, 130).Select(i => new Notification
            {
                DestinataireId = employee, Type = TypeNotification.DemandeAccesRefusee, Titre = $"x-{i}", Message = "m"
            }));
            return await Task.FromResult(0);
        });
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var token = await TokenAsync(client, "/Notifications");

        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(client, "/Notifications/MarquerToutesLues", token)).StatusCode);

        Assert.Equal(0, await InDbAsync(db => db.Notifications.CountAsync(n => n.DestinataireId == employee && !n.EstLue)));
        foreach (var odd in new[] { "int.MaxValue", "2147483647", "0", "abc", "" })
            Assert.True((int)(await client.GetAsync("/Notifications?page=" + odd)).StatusCode < 500, odd);
    }

    // ---- ObtenirTaille now answers 0 for a path outside the root: its callers must stay safe ----

    [Fact]
    public async Task A_version_recorded_with_a_path_outside_the_storage_is_refused_with_404_and_never_a_500()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var outside = Path.Combine(Path.GetTempPath(), "ged_outside_" + Guid.NewGuid().ToString("N") + ".pdf");
        await File.WriteAllTextAsync(outside, "%PDF-1.4 outside the storage");
        try
        {
            using (var scope = fixture.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                (await db.Versions.SingleAsync(v => v.Id == data.Versions["D1"])).CheminFichier = outside;
                await db.SaveChangesAsync();
            }

            var admin = await LoggedInAsync(RoleNames.AdministrateurIT);
            var download = await admin.GetAsync($"/Documents/Telecharger?versionId={data.Versions["D1"]}");
            Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
            var preview = await admin.GetAsync($"/Documents/Visualiser?versionId={data.Versions["D1"]}");
            Assert.True(preview.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, preview.StatusCode.ToString());
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Supervision")).StatusCode); // the page that used to crash
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Supervision/Coherence")).StatusCode);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    // ---- The e-mail queue under a failing relay: nothing spins, nothing is lost ----

    private sealed class FailingEmail : IServiceEmail
    {
        public bool IsActive => true;
        public int Calls;

        public Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<string?>("451 relay unavailable");
        }
    }

    [Fact]
    public async Task A_relay_that_refuses_everything_is_tried_once_per_message_then_backs_off_and_nothing_is_lost()
    {
        var fake = new FailingEmail();
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string>
        {
            ["BackgroundServices:EmailDispatchEnabled"] = "true",
            ["Email:IntervalleExpeditionSecondes"] = "1",
            ["Email:TailleLotExpedition"] = "20"
        }, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(fake);
        });
        _ = host.Factory.Server;
        for (var i = 0; i < 100; i++)
        {
            using var scope = host.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IFileCourriels>().EnfilerAsync("agent@africagoldenbank.com", $"f-{i}", "body");
        }

        for (var wait = 0; wait < 6; wait++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromSeconds(2)); // far below the first back-off (1 minute)
            await Task.Delay(500);
        }

        Assert.Equal(100, Volatile.Read(ref fake.Calls));                                                    // one attempt each, no spinning
        Assert.Equal(100, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE [Statut] = 0 AND [NombreTentatives] = 1")); // all still queued
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE [Statut] IN (1, 2)"));
    }

    // ---- The purge across several batches ----

    [Fact]
    public async Task The_purge_works_through_more_than_one_batch_and_leaves_unread_and_recent_ones()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var userId = await GedFixture.CreateUserAsync(host.Services, "bulk@africagoldenbank.com", RoleNames.AgentBancaire);
        Guid employee;
        await using (var db = host.NewContext()) employee = await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync();
        var cutoff = new DateTime(2026, 1, 1);

        await using (var db = host.NewContext())
        {
            db.Notifications.AddRange(Enumerable.Range(0, 2500).Select(i => new Notification
            {
                DestinataireId = employee, Type = TypeNotification.DemandeAccesAcceptee, Titre = "old", Message = "m", EstLue = true, DateLecture = cutoff.AddDays(-1 - i % 30)
            }));
            db.Notifications.AddRange(Enumerable.Range(0, 30).Select(i => new Notification
            {
                DestinataireId = employee, Type = TypeNotification.DemandeAccesAcceptee, Titre = "unread", Message = "m", EstLue = false
            }));
            db.Notifications.AddRange(Enumerable.Range(0, 30).Select(i => new Notification
            {
                DestinataireId = employee, Type = TypeNotification.DemandeAccesAcceptee, Titre = "recent", Message = "m", EstLue = true, DateLecture = cutoff.AddDays(5)
            }));
            await db.SaveChangesAsync();
        }

        int purged;
        await using (var db = host.NewContext()) purged = await NotificationRetention.PurgeAsync(db, cutoff);

        Assert.Equal(2500, purged);
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [Notifications] WHERE [Titre] = 'old'"));
        Assert.Equal(30, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [Notifications] WHERE [Titre] = 'unread'"));
        Assert.Equal(30, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [Notifications] WHERE [Titre] = 'recent'"));
    }

    // ---- Smoke test finding: an empty description silently blocked the category and type forms (no message was shown) ----

    [Fact]
    public async Task A_category_or_a_document_type_can_be_saved_without_a_description()
    {
        var admin = await LoggedInAsync(RoleNames.AdministrateurIT);
        var typeId = await InDbAsync(db => db.TypesDocument.Where(t => t.CodeReference == "PRO").Select(t => t.Id).SingleAsync());

        foreach (var page in new[] { "/Categorie/Create", "/TypeDocument/Create" })
            Assert.DoesNotContain("data-val-required=\"The Description field is required.\"",
                await (await admin.GetAsync(page)).Content.ReadAsStringAsync()); // no client-side rule that blocks the button silently

        var token = await TokenAsync(admin);
        var category = await PostAsync(admin, "/Categorie/Create", token, ("TypeDocumentId", typeId.ToString()), ("Nom", "Sans description"));
        Assert.Equal(HttpStatusCode.Redirect, category.StatusCode);
        Assert.Equal(string.Empty, await InDbAsync(db => db.Categories.Where(c => c.Nom == "Sans description").Select(c => c.Description).SingleAsync()));

        var type = await PostAsync(admin, "/TypeDocument/Create", token, ("Nom", "Sans description"), ("CodeReference", "SDX"), ("EstEspaceDedie", "false"));
        Assert.Equal(HttpStatusCode.Redirect, type.StatusCode);

        var categoryId = await InDbAsync(db => db.Categories.Where(c => c.Nom == "Sans description").Select(c => c.Id).SingleAsync());
        var edit = await PostAsync(admin, "/Categorie/Edit", token, ("Id", categoryId.ToString()), ("Nom", "Sans description bis"));
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);
    }
}
