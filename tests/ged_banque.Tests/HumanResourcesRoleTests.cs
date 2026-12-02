using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The human-resources role (RH): it imports, publishes and versions the types flagged ManagedByHumanResources (notes de
/// service, procédures) for every direction, and nothing else: no account management, no technical page, no other type.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class HumanResourcesRoleTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(HttpClient Client, string UserId, string Email)> SignInAsync(string role, string direction = "DCH")
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, role, direction);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return (client, userId, email);
    }

    private static async Task<string> TokenAsync(HttpClient client, string url)
    {
        var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, $"no anti-forgery token on {url}");
        return match.Groups[1].Value;
    }

    private static bool IsRefused(HttpResponseMessage response) =>
        response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
        || (response.StatusCode == HttpStatusCode.Redirect
            && (response.Headers.Location?.OriginalString.Contains("/Account/AccessDenied") == true
                || response.Headers.Location?.OriginalString.Contains("/Account/Login") == true));

    private async Task<T> InDbAsync<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = await action(db);
        await db.SaveChangesAsync();
        return result;
    }

    /// <summary>A dedicated space whose type human resources do NOT manage.</summary>
    private Task<(Guid TypeId, string Slug, Guid CategoryId)> OtherTypeAsync() => InDbAsync(async db =>
    {
        var code = "X" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var type = new TypeDocument
        {
            Nom = "Contrats " + code, CodeReference = code, Slug = "contrats-" + code.ToLowerInvariant(), EstEspaceDedie = true,
            ManagedByHumanResources = false
        };
        var category = new Categorie { Nom = "Général", TypeDocument = type };
        db.TypesDocument.Add(type);
        db.Categories.Add(category);
        return await Task.FromResult((type.Id, type.Slug, category.Id));
    });

    private static MultipartFormDataContent PublishForm(string token, Guid categoryId, Guid directionId, Guid? restrictedTo, string title)
    {
        var content = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new StringContent(title), "Titre" },
            { new StringContent(categoryId.ToString()), "CategorieId" },
            { new StringContent(directionId.ToString()), "DirectionId" },
            { new StringContent(restrictedTo is null ? "true" : "false"), "VisibleParTous" }
        };
        if (restrictedTo is { } direction) content.Add(new StringContent(direction.ToString()), "DirectionsAutoriseesIds");
        var file = new ByteArrayContent("%PDF-1.4 rh"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        content.Add(file, "Fichier", "note.pdf");
        return content;
    }

    [Fact]
    public async Task Human_resources_land_on_the_notes_de_service_after_signing_in_even_when_the_procedures_space_is_older()
    {
        async Task<string> LandingAsync(string role)
        {
            var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
            await fixture.CreateUserAsync(email, role, "DCH");
            var response = await GedFixture.LoginAsync(fixture.Factory.CreateAppClient(), email, GedFixture.TestPassword);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return response.Headers.Location!.OriginalString;
        }

        // The procedures space is made the OLDEST: the general rule (the oldest dedicated space) would send everybody there.
        var original = await InDbAsync(async db => (await db.TypesDocument.Where(t => t.CodeReference == "NSE" || t.CodeReference == "PRO")
            .ToListAsync()).ToDictionary(t => t.CodeReference, t => t.DateCreation));
        try
        {
            await InDbAsync(async db =>
            {
                await db.TypesDocument.Where(t => t.CodeReference == "PRO").ExecuteUpdateAsync(s => s.SetProperty(t => t.DateCreation, new DateTime(2020, 1, 1)));
                await db.TypesDocument.Where(t => t.CodeReference == "NSE").ExecuteUpdateAsync(s => s.SetProperty(t => t.DateCreation, new DateTime(2021, 1, 1)));
                return 0;
            });

            Assert.EndsWith("/espace/notes-de-service", await LandingAsync(RoleNames.HumanResources));
            Assert.EndsWith("/espace/procedures", await LandingAsync(RoleNames.AgentBancaire)); // the rule for the others is unchanged
        }
        finally
        {
            await InDbAsync(async db =>
            {
                foreach (var (code, created) in original)
                    await db.TypesDocument.Where(t => t.CodeReference == code).ExecuteUpdateAsync(s => s.SetProperty(t => t.DateCreation, created));
                return 0;
            });
        }
    }

    [Fact]
    public async Task An_account_that_is_both_editor_and_human_resources_archives_only_its_own_direction()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var email = $"both-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, RoleNames.Editeur, "JUR");
        using (var scope = fixture.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            Assert.True((await users.AddToRoleAsync((await users.FindByIdAsync(userId))!, RoleNames.HumanResources)).Succeeded);
        }

        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        var token = await TokenAsync(client, "/espace/notes-de-service/Create");

        // Notes (a type human resources manage) of the dataset: live ones and archived ones, of the AUD and JUR directions.
        async Task<Guid> NoteAsync(string direction, StatutDocument status) => await InDbAsync(db => db.Documents.AsNoTracking()
            .Where(d => d.Reference.StartsWith(data.Prefix) && d.EstActif && !d.EstBloque && d.Statut == status
                        && d.TypeDocument.ManagedByHumanResources && d.Direction.Code == direction)
            .Select(d => d.Id).FirstAsync());
        var otherLive = await NoteAsync("AUD", StatutDocument.EnCours);
        var ownLive = await NoteAsync("JUR", StatutDocument.EnCours);
        var otherArchived = await NoteAsync("AUD", StatutDocument.Archive);
        var ownArchived = await NoteAsync("JUR", StatutDocument.Archive);

        Task<HttpResponseMessage> Post(string action, Guid id) => client.PostAsync($"/Documents/{action}/{id}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        Task<StatutDocument> StatusOf(Guid id) => InDbAsync(db => db.Documents.AsNoTracking().Where(d => d.Id == id).Select(d => d.Statut).SingleAsync());

        // As human resources it may edit the note of the other direction (new version)... but as an editor it archives its own direction only.
        Assert.True(IsRefused(await Post("Archiver", otherLive)));
        Assert.Equal(StatutDocument.EnCours, await StatusOf(otherLive));
        Assert.Equal(HttpStatusCode.Redirect, (await Post("Archiver", ownLive)).StatusCode);
        Assert.Equal(StatutDocument.Archive, await StatusOf(ownLive));

        // The same goes for putting an archived note back in service.
        Assert.True(IsRefused(await Post("Desarchiver", otherArchived)));
        Assert.Equal(StatutDocument.Archive, await StatusOf(otherArchived));
        Assert.Equal(HttpStatusCode.Redirect, (await Post("Desarchiver", ownArchived)).StatusCode);
        Assert.Equal(StatutDocument.EnCours, await StatusOf(ownArchived));
    }

    [Fact]
    public async Task The_seeded_notes_de_service_and_procedures_are_managed_by_human_resources()
    {
        var flags = await InDbAsync(db => db.TypesDocument.AsNoTracking()
            .Where(t => t.CodeReference == "NSE" || t.CodeReference == "PRO").Select(t => t.ManagedByHumanResources).ToListAsync());
        Assert.Equal([true, true], flags);
    }

    [Fact]
    public async Task Human_resources_and_editors_reach_the_import_and_agents_never_do()
    {
        var (hr, _, _) = await SignInAsync(RoleNames.HumanResources);
        foreach (var slug in new[] { "notes-de-service", "procedures" })
        {
            var page = await hr.GetAsync($"/espace/{slug}/Importer");
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains("Importer depuis le serveur de fichiers", await page.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, (await hr.GetAsync($"/espace/{slug}/TelechargerModeleImport")).StatusCode);
        }

        // Browsing the import folder answers the analysis page (whatever the folder holds), never a refusal.
        var token = await TokenAsync(hr, "/espace/procedures/Importer");
        var analysis = await hr.PostAsync("/espace/procedures/AnalyserImportDossier", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["sousDossier"] = "", ["recursif"] = "true"
        }));
        Assert.Equal(HttpStatusCode.OK, analysis.StatusCode);

        // An editor imports too (from the folder of the space); an agent never does.
        var (editor, _, _) = await SignInAsync(RoleNames.Editeur, "AUD");
        foreach (var slug in new[] { "notes-de-service", "procedures" })
            Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"/espace/{slug}/Importer")).StatusCode);

        var (agent, _, _) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        foreach (var slug in new[] { "notes-de-service", "procedures" })
            Assert.True(IsRefused(await agent.GetAsync($"/espace/{slug}/Importer")), $"an agent must not reach the import of {slug}");
    }

    [Fact]
    public async Task Human_resources_are_refused_the_import_of_a_type_they_do_not_manage_even_by_direct_url()
    {
        var (_, slug, _) = await OtherTypeAsync();
        var (hr, _, _) = await SignInAsync(RoleNames.HumanResources);

        Assert.True(IsRefused(await hr.GetAsync($"/espace/{slug}/Importer")));
        var token = await TokenAsync(hr, "/espace/procedures/Importer");
        var confirm = await hr.PostAsync($"/espace/{slug}/ConfirmerImportDossier", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["sousDossier"] = "", ["recursif"] = "true"
        }));
        Assert.True(IsRefused(confirm));
        Assert.True(await InDbAsync(db => db.AnomaliesLog.AnyAsync(a => a.TypeAnomalie == TypeAnomalie.TentativeModification
                                                                      && a.Description.Contains("importation"))));
    }

    [Fact]
    public async Task Human_resources_publish_a_note_for_another_direction_restricted_to_it_and_nothing_is_added_for_their_own()
    {
        var (hr, _, _) = await SignInAsync(RoleNames.HumanResources);
        var (jur, category) = await InDbAsync(async db => (
            await db.Directions.Where(d => d.Code == "JUR").Select(d => d.Id).SingleAsync(),
            await db.Categories.Where(c => c.TypeDocument.CodeReference == "NSE").Select(c => c.Id).FirstAsync()));

        var form = await (await hr.GetAsync("/espace/notes-de-service/Create")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("disabled", Regex.Match(form, "<select[^>]*id=\"DirectionId\"[^>]*>").Value); // the direction is chosen
        var token = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        var title = "Note RH " + Guid.NewGuid().ToString("N")[..6];
        var response = await hr.PostAsync("/espace/notes-de-service/Create", PublishForm(token, category, jur, jur, title));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        // The list reached after the publication opens the pop-up offering to inform by e-mail (the id travels through TempData).
        var list = WebUtility.HtmlDecode(await (await hr.GetAsync(response.Headers.Location)).Content.ReadAsStringAsync());
        Assert.Contains("id=\"annonce-invitation\"", list);
        Assert.Contains("Voulez-vous informer les personnes concernées par mail ?", list);
        Assert.Contains("/Documents/Annoncer/", list);

        var document = await InDbAsync(db => db.Documents.AsNoTracking().Include(d => d.DirectionsAutorisees).Include(d => d.Versions)
            .SingleAsync(d => d.Titre == title));
        Assert.Equal(jur, document.DirectionId);
        Assert.Equal([jur], document.DirectionsAutorisees.Select(d => d.Id).ToArray()); // DCH was not added
        Assert.StartsWith("NSE-", document.Reference);
        Assert.Single(document.Versions);
    }

    [Fact]
    public async Task Human_resources_cannot_publish_nor_see_the_restricted_documents_of_a_type_they_do_not_manage()
    {
        var (typeId, slug, category) = await OtherTypeAsync();
        var (hr, _, _) = await SignInAsync(RoleNames.HumanResources);
        var jur = await InDbAsync(db => db.Directions.Where(d => d.Code == "JUR").Select(d => d.Id).SingleAsync());

        var token = await TokenAsync(hr, "/espace/procedures/Create");
        var title = "Contrat " + Guid.NewGuid().ToString("N")[..6];
        Assert.True(IsRefused(await hr.PostAsync($"/espace/{slug}/Create", PublishForm(token, category, jur, null, title))));
        Assert.False(await InDbAsync(db => db.Documents.AnyAsync(d => d.Titre == title)));

        // A restricted JUR document of that type, published by an administrator: invisible to human resources.
        var documentId = await InDbAsync(async db =>
        {
            var author = await db.Employes.FirstAsync();
            var document = new Document
            {
                Reference = "CTR-" + Guid.NewGuid().ToString("N")[..6], Titre = "Contrat restreint", DatePublication = DateTime.Now,
                EmployeId = author.Id, DirectionId = jur, CategorieId = category, TypeDocumentId = typeId, VisibleParTous = false
            };
            document.DirectionsAutorisees.Add(await db.Directions.SingleAsync(d => d.Id == jur));
            db.Documents.Add(document);
            return document.Id;
        });
        Assert.Equal(HttpStatusCode.NotFound, (await hr.GetAsync($"/Documents/Details/{documentId}")).StatusCode);
    }

    [Fact]
    public async Task Human_resources_manage_no_account_and_reach_no_technical_page()
    {
        var (hr, _, _) = await SignInAsync(RoleNames.HumanResources);
        var someone = await InDbAsync(db => db.Employes.Select(e => e.Id).FirstAsync());

        foreach (var url in new[] { "/User", "/User/Create", $"/User/Edit?employeId={someone}", "/Direction", "/TypeDocument", "/Categorie",
                     "/Supervision", "/Supervision/Coherence", "/AuditLog", "/DemandesAcces", "/GuideUtilisation/Gerer" })
            Assert.True(IsRefused(await hr.GetAsync(url)), $"{url} must be refused to human resources");

        var token = await TokenAsync(hr, "/espace/procedures");
        foreach (var action in new[] { "Deactivate", "Reactivate", "SendSetupLink", "Unlock", "ResetMfa" })
        {
            var response = await hr.PostAsync($"/User/{action}?employeId={someone}",
                new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
            Assert.True(IsRefused(response), $"{action} must be refused to human resources");
        }

        // The category list of a type (used by the publication form) is the one thing of that controller they read.
        var nse = await InDbAsync(db => db.TypesDocument.Where(t => t.CodeReference == "NSE").Select(t => t.Id).SingleAsync());
        Assert.Equal(HttpStatusCode.OK, (await hr.GetAsync($"/Categorie/ParType?typeDocumentId={nse}")).StatusCode);
    }

    [Fact]
    public async Task An_administrator_creates_a_human_resources_account_and_an_editor_cannot()
    {
        var (admin, _, _) = await SignInAsync(RoleNames.AdministrateurIT, "AUD");
        var dch = await InDbAsync(db => db.Directions.Where(d => d.Code == "DCH").Select(d => d.Id).SingleAsync());
        Assert.Contains($"value=\"{RoleNames.HumanResources}\"", await (await admin.GetAsync("/User/Create")).Content.ReadAsStringAsync());

        async Task<HttpResponseMessage> CreateAsync(HttpClient client, string email) => await client.PostAsync("/User/Create",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = await TokenAsync(client, "/User/Create"),
                ["Nom"] = "Ressources", ["Prenom"] = "Humaines", ["Email"] = email, ["DirectionId"] = dch.ToString(),
                ["Role"] = RoleNames.HumanResources
            }));

        var hrEmail = $"rh-{Guid.NewGuid():N}@africagoldenbank.com";
        Assert.Equal(HttpStatusCode.Redirect, (await CreateAsync(admin, hrEmail)).StatusCode);

        var (editor, _, _) = await SignInAsync(RoleNames.Editeur, "DCH");
        var byEditor = $"rh-{Guid.NewGuid():N}@africagoldenbank.com";
        Assert.True(IsRefused(await editor.GetAsync("/User/Create")));
        var forged = await editor.PostAsync("/User/Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = await TokenAsync(editor, "/espace/notes-de-service/Create"),
            ["Nom"] = "Ressources", ["Prenom"] = "Humaines", ["Email"] = byEditor, ["DirectionId"] = dch.ToString(),
            ["Role"] = RoleNames.HumanResources
        }));
        Assert.True(IsRefused(forged));

        using var scope = fixture.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var created = (await users.FindByEmailAsync(hrEmail))!;
        Assert.Equal([RoleNames.HumanResources], (await users.GetRolesAsync(created)).ToArray());
        Assert.Null(created.PasswordHash); // chosen through a one-time link, never set by the administrator
        Assert.Null(await users.FindByEmailAsync(byEditor)); // an editor creates no account at all
    }

    [Fact]
    public async Task An_administrator_resets_the_second_factor_of_a_human_resources_account()
    {
        var (admin, _, _) = await SignInAsync(RoleNames.AdministrateurIT, "AUD");
        var hrEmail = $"rh-{Guid.NewGuid():N}@africagoldenbank.com";
        var hrUserId = await fixture.CreateUserAsync(hrEmail, RoleNames.HumanResources, "DCH");
        var employeId = await InDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == hrUserId)).TwoFactorEnabled = true;
            return await db.Employes.Where(e => e.UtilisateurId == hrUserId).Select(e => e.Id).SingleAsync();
        });

        var response = await admin.PostAsync($"/User/ResetMfa?employeId={employeId}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = await TokenAsync(admin, "/User") }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        var user = await InDbAsync(db => db.Users.AsNoTracking().SingleAsync(u => u.Id == hrUserId));
        Assert.False(user.TwoFactorEnabled);
        Assert.Null(user.PasswordHash);
        Assert.True(user.MustChangePassword);
    }

    [Fact]
    public async Task Without_the_second_factor_requirement_an_administrator_and_human_resources_reach_the_application_directly()
    {
        // The second factor is required from nobody by default: neither role is sent to the enrolment page.
        foreach (var (role, url) in new[] { (RoleNames.AdministrateurIT, "/Supervision"), (RoleNames.HumanResources, "/espace/procedures") })
        {
            var (client, userId, _) = await SignInAsync(role, role == RoleNames.HumanResources ? "DCH" : "AUD");
            Assert.False(await InDbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.TwoFactorEnabled).SingleAsync()));
            var page = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        }
    }

    [Fact]
    public async Task A_human_resources_account_without_a_second_factor_reaches_only_the_enrolment_page()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Security:HumanResourcesMfaRequired"] = "true" });
        _ = host.Factory.Server;
        var email = $"rh-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.HumanResources, "DCH");
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        var page = await client.GetAsync("/espace/procedures");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Contains("/Account/EnrollMfa", page.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/EnrollMfa")).StatusCode);

        // An editor is not concerned by this requirement.
        var editorEmail = $"ed-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, editorEmail, RoleNames.Editeur, "AUD");
        var editor = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(editor, editorEmail, GedFixture.TestPassword);
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync("/espace/procedures")).StatusCode);
    }
}
