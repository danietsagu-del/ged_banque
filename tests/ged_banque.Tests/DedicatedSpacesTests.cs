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

/// <summary>Plan item 1.0: document spaces are resolved by Id (never by name).</summary>
[Collection(GedCollection.Name)]
public sealed class DedicatedSpacesTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> SignedInAsync(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role);
        var client = fixture.Factory.CreateAppClient();
        var login = await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return client;
    }

    private async Task<string> LoginLocationAsync(string role)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role);
        var client = fixture.Factory.CreateAppClient();
        var login = await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        return login.Headers.Location!.OriginalString;
    }

    private async Task ChangeAsync(Func<ApplicationDbContext, Task> change)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await change(db);
        await db.SaveChangesAsync();
    }

    private async Task AddDocumentAsync(string typeCode, string reference)
    {
        await ChangeAsync(async db =>
        {
            var type = await db.TypesDocument.SingleAsync(t => t.CodeReference == typeCode);
            var category = await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id);
            var employe = await db.Employes.FirstAsync();
            var direction = await db.Directions.FirstAsync(d => d.Code == "AUD");
            var document = new Document
            {
                Reference = reference, Titre = "Titre " + reference, DatePublication = DateTime.Now,
                EmployeId = employe.Id, DirectionId = direction.Id, CategorieId = category.Id, TypeDocumentId = type.Id
            };
            db.Documents.Add(document);
            db.Versions.Add(new VersionDocument
            {
                Document = document, NumeroVersion = 1, DateDebutValidite = DateTime.Now, CheminFichier = $"document/{document.Id}/f.pdf"
            });
        });
    }

    [Fact]
    public async Task Renaming_a_type_does_not_break_its_space()
    {
        var client = await SignedInAsync(RoleNames.AdministrateurIT);
        await AddDocumentAsync("NSE", "NSE-7001");
        await AddDocumentAsync("PRO", "PRO-7001");
        await ChangeAsync(async db =>
            (await db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE")).Nom = "Communications internes");

        var list = await client.GetAsync("/espace/notes-de-service");
        var html = await list.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains("NSE-7001", html);
        Assert.DoesNotContain("PRO-7001", html); // the space still filters on the type, not on its old name

        var create = await client.GetAsync("/espace/notes-de-service/Create");
        Assert.Equal(HttpStatusCode.OK, create.StatusCode);

        var other = await client.GetAsync("/espace/procedures");
        var otherHtml = await other.Content.ReadAsStringAsync();
        Assert.Contains("PRO-7001", otherHtml);
        Assert.DoesNotContain("NSE-7001", otherHtml);
    }

    [Fact]
    public async Task The_old_addresses_redirect_permanently_to_the_dedicated_space()
    {
        var client = await SignedInAsync(RoleNames.AgentBancaire);

        var procedures = await client.GetAsync("/Procedures");
        var details = await client.GetAsync("/Procedures/Details/abc");
        var notes = await client.GetAsync("/NotesDeService/Create?x=1");

        Assert.Equal(HttpStatusCode.MovedPermanently, procedures.StatusCode);
        Assert.Equal("/espace/procedures", procedures.Headers.Location!.OriginalString);
        Assert.Equal("/espace/procedures/Details/abc", details.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.MovedPermanently, notes.StatusCode);
        Assert.Equal("/espace/notes-de-service/Create?x=1", notes.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task The_old_addresses_follow_the_type_even_when_it_is_renamed_and_stop_when_the_space_is_disabled()
    {
        var client = await SignedInAsync(RoleNames.AgentBancaire);
        await ChangeAsync(async db =>
            (await db.TypesDocument.SingleAsync(t => t.CodeReference == "PRO")).Nom = "Mode opératoire");

        var renamed = await client.GetAsync("/Procedures");
        Assert.Equal("/espace/procedures", renamed.Headers.Location!.OriginalString);

        await ChangeAsync(async db =>
            (await db.TypesDocument.SingleAsync(t => t.CodeReference == "PRO")).EstEspaceDedie = false);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Procedures")).StatusCode);
    }

    [Fact]
    public async Task An_anonymous_visitor_of_an_old_address_is_sent_to_the_login_page()
    {
        var client = fixture.Factory.CreateAppClient();

        var response = await client.GetAsync("/Procedures");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Account/Login", response.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData(RoleNames.AgentBancaire)]
    [InlineData(RoleNames.Editeur)]
    public async Task After_sign_in_agents_and_editors_land_on_the_first_dedicated_space(string role)
    {
        Assert.Equal("/espace/notes-de-service", await LoginLocationAsync(role));

        // Even after the first type is renamed.
        await ChangeAsync(async db =>
            (await db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE")).Nom = "Autre nom");
        Assert.Equal("/espace/notes-de-service", await LoginLocationAsync(role));
    }

    [Fact]
    public async Task Without_any_dedicated_space_the_landing_page_is_the_document_list()
    {
        await ChangeAsync(async db =>
        {
            foreach (var type in db.TypesDocument) type.EstEspaceDedie = false;
            await Task.CompletedTask;
        });

        Assert.Equal("/Documents", await LoginLocationAsync(RoleNames.AgentBancaire));
    }

    [Fact]
    public async Task Administrators_still_land_on_the_supervision_page()
    {
        Assert.Equal("/Supervision", await LoginLocationAsync(RoleNames.AdministrateurIT));
    }

    [Fact]
    public async Task The_supervision_page_still_works_after_a_type_is_renamed()
    {
        var client = await SignedInAsync(RoleNames.AdministrateurIT);
        await ChangeAsync(async db =>
        {
            (await db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE")).Nom = "Renommé";
            (await db.TypesDocument.SingleAsync(t => t.CodeReference == "PRO")).Nom = "Renommé aussi";
        });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Supervision")).StatusCode);
    }

    [Theory]
    [InlineData("NSE", "notes-de-service", "NOTES_SERVICE")]
    [InlineData("PRO", "procedures", "PROCEDURES")]
    [InlineData("CRD", "demandes-de-credit", "DEMANDES_DE_CREDIT")]
    [InlineData(null, null, "DOCUMENTS")]
    public void The_zip_segment_follows_the_reference_code_or_the_slug_never_the_name(
        string? code, string? slug, string expected)
    {
        Assert.Equal(expected, ArchiveZipService.ConstruireSegment(code, slug));
    }
}

/// <summary>Source-level rule of plan item 1.0.</summary>
public sealed class NoTypeNameFilterTests
{
    internal static IEnumerable<string> NameFilters(string source) =>
        Regex.Matches(source, @"\bTypeDocument\??\.Nom\s*==|\bt\s*\.\s*Nom\s*==|\.Nom\s*==\s*TypeImposeNom")
            .Select(m => m.Value);

    [Fact]
    public void The_name_filter_detector_catches_what_it_is_meant_to_catch()
    {
        Assert.NotEmpty(NameFilters("requete.Where(d => d.TypeDocument.Nom == typeNom)"));
        Assert.NotEmpty(NameFilters("FirstOrDefaultAsync(t => t.Nom == nomType)"));
        Assert.NotEmpty(NameFilters("d.TypeDocument?.Nom == x"));
        Assert.Empty(NameFilters("d.TypeDocumentId == typeId && c.Nom == nomNormalise"));
    }

    [Fact]
    public void No_document_type_is_looked_up_or_filtered_by_its_name()
    {
        var offenders = RepositoryPaths.AppSourceFiles(".cs")
            .Where(f => NameFilters(File.ReadAllText(f)).Any())
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f))
            .ToList();

        Assert.True(offenders.Count == 0, "Resolve the type by Id or reference code in: " + string.Join(", ", offenders));
    }
}
