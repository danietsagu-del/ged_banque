using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.10 (Q4, Q9): types and categories are for administrators; the category list of the document form stays open to editors.</summary>
[Collection(GedCollection.Name)]
public sealed class RoleRestrictionTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> SignIn(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static bool IsRefused(HttpResponseMessage r) =>
        r.StatusCode == HttpStatusCode.Forbidden
        || (r.StatusCode == HttpStatusCode.Redirect && r.Headers.Location!.OriginalString.Contains("AccessDenied"));

    [Fact]
    public async Task An_editor_is_refused_on_types_and_category_management_but_an_admin_is_not()
    {
        var editor = await SignIn(RoleNames.Editeur);
        var admin = await SignIn(RoleNames.AdministrateurIT);

        foreach (var url in new[] { "/TypeDocument", "/TypeDocument/Create", "/Categorie", "/Categorie/Create", "/Direction" })
        {
            Assert.True(IsRefused(await editor.GetAsync(url)), $"editor must be refused on {url}");
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(url)).StatusCode);
        }
    }

    [Fact]
    public async Task An_editor_cannot_post_category_changes()
    {
        var editor = await SignIn(RoleNames.Editeur);
        var html = await (await editor.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var category = await Db(db => db.Categories.Select(c => c.Id).FirstAsync());

        var response = await editor.PostAsync($"/Categorie/Delete/{category}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.True(IsRefused(response));
        Assert.True(await Db(db => db.Categories.AnyAsync(c => c.Id == category)));
    }

    [Fact]
    public async Task The_category_list_for_the_document_form_stays_open_to_editors_and_admins_but_not_to_agents()
    {
        var typeId = await Db(db => db.TypesDocument.Where(t => t.CodeReference == "NSE").Select(t => t.Id).FirstAsync());
        foreach (var role in new[] { RoleNames.Editeur, RoleNames.AdministrateurIT })
        {
            var response = await (await SignIn(role)).GetAsync($"/Categorie/ParType?typeDocumentId={typeId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Autre", await response.Content.ReadAsStringAsync());
        }

        Assert.True(IsRefused(await (await SignIn(RoleNames.AgentBancaire)).GetAsync($"/Categorie/ParType?typeDocumentId={typeId}")));
    }

    [Fact]
    public async Task The_reference_code_of_a_type_is_locked_once_documents_exist_and_the_menu_hides_the_admin_entries_from_editors()
    {
        var admin = await SignIn(RoleNames.AdministrateurIT);
        var nse = await Db(db => db.TypesDocument.AsNoTracking().FirstAsync(t => t.CodeReference == "NSE"));
        await Db(async db =>
        {
            db.Documents.Add(new Document
            {
                Reference = "NSE-9001", Titre = "t", DatePublication = DateTime.Now, EmployeId = (await db.Employes.FirstAsync()).Id,
                DirectionId = (await db.Directions.FirstAsync()).Id, CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == nse.Id)).Id, TypeDocumentId = nse.Id
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var html = await (await admin.GetAsync("/TypeDocument/Create")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        await admin.PostAsync("/TypeDocument/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Id"] = nse.Id.ToString(), ["Nom"] = nse.Nom, ["CodeReference"] = "ZZZ", ["Description"] = "d", ["EstEspaceDedie"] = "true", ["__RequestVerificationToken"] = token
        }));
        Assert.Equal("NSE", (await Db(db => db.TypesDocument.AsNoTracking().SingleAsync(t => t.Id == nse.Id))).CodeReference);

        var editorMenu = await (await (await SignIn(RoleNames.Editeur)).GetAsync("/Documents")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("/Direction", editorMenu);
        Assert.DoesNotContain("/TypeDocument", editorMenu);
        Assert.DoesNotContain("/Categorie\"", editorMenu);
        Assert.Contains("/User", editorMenu);
    }

    private async Task<T> Db<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
