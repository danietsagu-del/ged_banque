using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.13: directions, document types and categories cannot be deleted from under their data; changes are audited.</summary>
[Collection(GedCollection.Name)]
public sealed class ReferenceDataTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> AdminAsync()
    {
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.AdministrateurIT);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> TokenAsync(HttpClient client)
    {
        var html = await (await client.GetAsync("/Direction/Create")).Content.ReadAsStringAsync();
        return Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string token, params (string Key, string Value)[] fields)
    {
        var data = fields.ToDictionary(f => f.Key, f => f.Value);
        data["__RequestVerificationToken"] = token;
        return client.PostAsync(url, new FormUrlEncodedContent(data));
    }

    /// <summary>Follows the redirect of a POST and returns the decoded page (where the flash message is shown).</summary>
    private static async Task<string> FollowAsync(HttpClient client, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var page = await client.GetAsync(response.Headers.Location);
        return WebUtility.HtmlDecode(await page.Content.ReadAsStringAsync());
    }

    private async Task<T> InDbAsync<T>(Func<ApplicationDbContext, Task<T>> action)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = await action(db);
        await db.SaveChangesAsync();
        return result;
    }

    private Task<Guid> NewDirectionAsync(string code) => InDbAsync(async db =>
    {
        var direction = new Direction { Code = code, Nom = "Direction " + code };
        db.Directions.Add(direction);
        return await Task.FromResult(direction.Id);
    });

    /// <summary>A document owned by <paramref name="ownerCode"/>, optionally restricted to the given directions.</summary>
    private Task<Guid> NewDocumentAsync(string ownerCode, string[]? restrictedTo = null, Action<Document>? change = null) =>
        InDbAsync(async db =>
        {
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            var category = await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id);
            var author = await db.Employes.FirstAsync();
            var owner = await db.Directions.SingleAsync(d => d.Code == ownerCode);
            var document = new Document
            {
                Reference = "RD-" + Guid.NewGuid().ToString("N")[..8], Titre = "t", DatePublication = DateTime.Now, EmployeId = author.Id,
                DirectionId = owner.Id, CategorieId = category.Id, TypeDocumentId = type.Id
            };
            if (restrictedTo != null)
            {
                document.VisibleParTous = false;
                foreach (var code in restrictedTo)
                    document.DirectionsAutorisees.Add(await db.Directions.SingleAsync(d => d.Code == code));
            }

            change?.Invoke(document);
            db.Documents.Add(document);
            return document.Id;
        });

    private Task<bool> DirectionExistsAsync(Guid id) => InDbAsync(db => db.Directions.AnyAsync(d => d.Id == id));

    // --- Directions -------------------------------------------------------------------------------

    [Fact]
    public async Task A_direction_referenced_by_document_restrictions_cannot_be_deleted_and_the_message_gives_the_count()
    {
        var admin = await AdminAsync();
        var target = await NewDirectionAsync("RST");
        await NewDocumentAsync("AUD", ["RST"]);
        await NewDocumentAsync("AUD", ["RST", "JUR"]);

        var page = await FollowAsync(admin, await PostAsync(admin, $"/Direction/Delete/{target}", await TokenAsync(admin)));

        Assert.Contains("Impossible de supprimer cette direction", page);
        Assert.Contains("2 document(s) sont réservés à cette direction", page);
        Assert.True(await DirectionExistsAsync(target));
        // The restriction rows are untouched.
        Assert.Equal(2, await InDbAsync(db => db.Documents.CountAsync(d => d.DirectionsAutorisees.Any(a => a.Id == target))));
    }

    [Fact]
    public async Task A_direction_owning_documents_or_employing_people_cannot_be_deleted()
    {
        var admin = await AdminAsync();
        var owner = await NewDirectionAsync("OWN");
        await NewDocumentAsync("OWN");
        var token = await TokenAsync(admin);

        var page = await FollowAsync(admin, await PostAsync(admin, $"/Direction/Delete/{owner}", token));
        Assert.Contains("1 document(s) lui appartiennent", page);

        var aud = await InDbAsync(db => db.Directions.Where(d => d.Code == "AUD").Select(d => d.Id).SingleAsync());
        var withEmployees = await FollowAsync(admin, await PostAsync(admin, $"/Direction/Delete/{aud}", token));
        Assert.Contains("employé(s) y sont rattachés", withEmployees);
        Assert.True(await DirectionExistsAsync(owner));
        Assert.True(await DirectionExistsAsync(aud));
    }

    [Fact]
    public async Task An_unused_direction_is_deleted_and_the_deletion_is_audited()
    {
        var admin = await AdminAsync();
        var unused = await NewDirectionAsync("UNU");

        var page = await FollowAsync(admin, await PostAsync(admin, $"/Direction/Delete/{unused}", await TokenAsync(admin)));

        Assert.Contains("Direction supprimée", page);
        Assert.False(await DirectionExistsAsync(unused));
        Assert.True(await InDbAsync(db => db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.DirectionDeleted && a.Cible == "UNU")));
    }

    [Fact]
    public async Task A_constraint_error_nobody_checked_for_gives_a_french_message_not_an_error_page()
    {
        var admin = await AdminAsync();
        var target = await NewDirectionAsync("FKX");

        // A table the controller knows nothing about references the direction: the database refuses (error 547).
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        try
        {
            await ExecuteAsync(connection,
                "CREATE TABLE TestReferencesDirection (Id int IDENTITY PRIMARY KEY, DirectionId uniqueidentifier NOT NULL " +
                "REFERENCES Directions(Id))");
            await ExecuteAsync(connection, $"INSERT INTO TestReferencesDirection (DirectionId) VALUES ('{target}')");

            var response = await PostAsync(admin, $"/Direction/Delete/{target}", await TokenAsync(admin));
            var page = await FollowAsync(admin, response);

            Assert.Contains("Impossible de supprimer cette direction : des données y sont encore rattachées.", page);
            Assert.True(await DirectionExistsAsync(target));
        }
        finally
        {
            await ExecuteAsync(connection, "IF OBJECT_ID('TestReferencesDirection') IS NOT NULL DROP TABLE TestReferencesDirection");
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Creating_and_editing_a_direction_are_audited()
    {
        var admin = await AdminAsync();
        var token = await TokenAsync(admin);

        await PostAsync(admin, "/Direction/Create", token, ("Nom", "Direction audit"), ("Code", "AUDX"));
        var id = await InDbAsync(db => db.Directions.Where(d => d.Code == "AUDX").Select(d => d.Id).SingleAsync());
        await PostAsync(admin, "/Direction/Edit", token, ("Id", id.ToString()), ("Nom", "Direction audit 2"), ("Code", "AUDX"));

        Assert.True(await InDbAsync(db => db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.DirectionCreated && a.Cible == "AUDX")));
        Assert.True(await InDbAsync(db => db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.DirectionUpdated && a.Cible == "AUDX")));
    }

    // --- Document types and categories -------------------------------------------------------------

    private async Task<(Guid Type, Guid Category)> NewTypeWithCategoryAsync(string code) => await InDbAsync(async db =>
    {
        var type = new TypeDocument { Nom = "Type " + code, CodeReference = code, Description = "d", Slug = code.ToLowerInvariant() };
        var category = new Categorie { Nom = "Cat " + code, TypeDocument = type };
        db.Categories.Add(category);
        return await Task.FromResult((type.Id, category.Id));
    });

    [Fact]
    public async Task A_document_type_with_categories_cannot_be_deleted()
    {
        var admin = await AdminAsync();
        var (type, _) = await NewTypeWithCategoryAsync("TCAT");

        var page = await FollowAsync(admin, await PostAsync(admin, $"/TypeDocument/Delete/{type}", await TokenAsync(admin)));

        Assert.Contains("Impossible de supprimer ce type de document", page);
        Assert.Contains("1 catégorie(s) lui sont rattachées", page);
        Assert.True(await InDbAsync(db => db.TypesDocument.AnyAsync(t => t.Id == type)));
    }

    [Fact]
    public async Task An_empty_document_type_is_deleted_and_audited()
    {
        var admin = await AdminAsync();
        var type = await InDbAsync(async db =>
        {
            var t = new TypeDocument { Nom = "Vide", CodeReference = "VIDE", Description = "d", Slug = "vide" };
            db.TypesDocument.Add(t);
            return await Task.FromResult(t.Id);
        });

        var page = await FollowAsync(admin, await PostAsync(admin, $"/TypeDocument/Delete/{type}", await TokenAsync(admin)));

        Assert.Contains("Type de document supprimé", page);
        Assert.True(await InDbAsync(db => db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.DocumentTypeDeleted && a.Cible == "VIDE")));
    }

    [Fact]
    public async Task A_category_used_by_an_archived_document_cannot_be_deleted()
    {
        var admin = await AdminAsync();
        var category = await InDbAsync(db => db.Categories.Select(c => c.Id).FirstAsync());
        await NewDocumentAsync("AUD", null, d =>
        {
            d.CategorieId = category;
            d.Statut = StatutDocument.Archive;
            d.DateArchivage = DateTime.Now;
        });

        var page = await FollowAsync(admin, await PostAsync(admin, $"/Categorie/Delete/{category}", await TokenAsync(admin)));

        Assert.Contains("Impossible de supprimer : des documents utilisent encore cette catégorie.", page);
        Assert.True(await InDbAsync(db => db.Categories.AnyAsync(c => c.Id == category)));
    }

    [Fact]
    public async Task Types_and_categories_are_audited_on_creation_edit_and_deletion()
    {
        var admin = await AdminAsync();
        var token = await TokenAsync(admin);

        await PostAsync(admin, "/TypeDocument/Create", token,
            ("Nom", "Circulaires"), ("CodeReference", "CIR"), ("Description", "d"), ("EstEspaceDedie", "false"));
        var type = await InDbAsync(db => db.TypesDocument.Where(t => t.CodeReference == "CIR").Select(t => t.Id).SingleAsync());
        await PostAsync(admin, "/TypeDocument/Edit", token,
            ("Id", type.ToString()), ("Nom", "Circulaires 2"), ("CodeReference", "CIR"), ("Description", "d"), ("EstEspaceDedie", "false"));

        await PostAsync(admin, "/Categorie/Create", token, ("Nom", "Générales"), ("TypeDocumentId", type.ToString()));
        var category = await InDbAsync(db => db.Categories.Where(c => c.TypeDocumentId == type).Select(c => c.Id).SingleAsync());
        await PostAsync(admin, "/Categorie/Edit", token, ("Id", category.ToString()), ("Nom", "Générales 2"));
        await PostAsync(admin, "/Categorie/Delete/" + category, token);
        await PostAsync(admin, "/TypeDocument/Delete/" + type, token);

        foreach (var action in new[]
                 {
                     TypeActionAudit.DocumentTypeCreated, TypeActionAudit.DocumentTypeUpdated, TypeActionAudit.DocumentTypeDeleted,
                     TypeActionAudit.CategoryCreated, TypeActionAudit.CategoryUpdated, TypeActionAudit.CategoryDeleted
                 })
            Assert.True(await InDbAsync(db => db.AuditLogs.AnyAsync(a => a.TypeAction == action)), $"missing audit row: {action}");
    }
}
