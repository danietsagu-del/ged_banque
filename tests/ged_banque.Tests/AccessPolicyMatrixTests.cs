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
/// Plan item 1.1: the access rules as one table. Documents (D1..D9) x subjects, checked at query level
/// (FilterVisible, FilterEditable) and through EvaluateAsync (archive gate: Q6, Q7).
/// </summary>
[Collection(GedCollection.Name)]
public sealed class AccessPolicyMatrixTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    // Documents, all authored in the AUD direction unless stated:
    //  D1 public            D2 restricted to JUR      D3 restricted to AUD     D4 restricted, nobody authorized
    //  D5 public, blocked   D6 public, inactive       D7 public, archived      D8 public, archived, owned by JUR
    //  D9 public, owned by JUR
    internal static readonly string[] AllDocuments = ["D1", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9"];

    // Archivable: the documents the subject may archive or reactivate, when it differs from Editable (human resources
    // publish new versions but never archive).
    internal sealed record Expectation(string[] Visible, string[] Editable, string[] Granted, string[] ArchiveRequired, string[]? Archivable = null)
    {
        public string[] MayArchive => Archivable ?? Editable;
    }

    private static readonly string[] None = [];

    internal static readonly Dictionary<string, Expectation> Expected = new()
    {
        // Administrators see blocked and restricted documents; an inactive document stays hidden; a blocked one is not editable.
        ["admin"] = new(
            Visible: ["D1", "D2", "D3", "D4", "D5", "D7", "D8", "D9"],
            Editable: ["D1", "D2", "D3", "D4", "D7", "D8", "D9"],
            Granted: ["D1", "D2", "D3", "D4", "D5", "D7", "D8", "D9"],
            ArchiveRequired: None),

        // Editors publish and version every document they may see, whatever its direction, but archive their own direction only (Q1,
        // lifted for publishing); the archived document of the other direction needs a request (Q7).
        ["editorAUD"] = new(
            Visible: ["D1", "D3", "D7", "D8", "D9"],
            Editable: ["D1", "D3", "D7", "D8", "D9"],
            Granted: ["D1", "D3", "D7", "D9"],
            ArchiveRequired: ["D8"],
            Archivable: ["D1", "D3", "D7"]),

        ["editorJUR"] = new(
            Visible: ["D1", "D2", "D7", "D8", "D9"],
            Editable: ["D1", "D2", "D7", "D8", "D9"],
            Granted: ["D1", "D2", "D8", "D9"],
            ArchiveRequired: ["D7"],
            Archivable: ["D8", "D9"]),

        // Agents never edit and always file a request for an archived document.
        ["agentAUD"] = new(
            Visible: ["D1", "D3", "D7", "D8", "D9"],
            Editable: None,
            Granted: ["D1", "D3", "D9"],
            ArchiveRequired: ["D7", "D8"]),

        ["agentJUR"] = new(
            Visible: ["D1", "D2", "D7", "D8", "D9"],
            Editable: None,
            Granted: ["D1", "D2", "D9"],
            ArchiveRequired: ["D7", "D8"]),

        // Human resources (direction DCH): every document of the types they manage (all of D1..D9 are notes de service),
        // whatever the direction or the restriction, but never a blocked or inactive one; they version, never archive.
        ["hrDCH"] = new(
            Visible: ["D1", "D2", "D3", "D4", "D7", "D8", "D9"],
            Editable: ["D1", "D2", "D3", "D4", "D7", "D8", "D9"],
            Granted: ["D1", "D2", "D3", "D4", "D7", "D8", "D9"],
            ArchiveRequired: None,
            Archivable: None),

        // An inactive account, and a non-administrator without an Employe, are refused everything.
        ["inactiveAdmin"] = new(None, None, None, None),
        ["agentWithoutEmploye"] = new(None, None, None, None)
    };

    private async Task<Dictionary<string, AccessSubject>> CreateSubjectsAsync()
    {
        string Email(string name) => $"{name}-{Guid.NewGuid():N}@africagoldenbank.com";
        var ids = new Dictionary<string, string>
        {
            ["admin"] = await fixture.CreateUserAsync(Email("admin"), RoleNames.AdministrateurIT, "AUD"),
            ["editorAUD"] = await fixture.CreateUserAsync(Email("editoraud"), RoleNames.Editeur, "AUD"),
            ["editorJUR"] = await fixture.CreateUserAsync(Email("editorjur"), RoleNames.Editeur, "JUR"),
            ["agentAUD"] = await fixture.CreateUserAsync(Email("agentaud"), RoleNames.AgentBancaire, "AUD"),
            ["agentJUR"] = await fixture.CreateUserAsync(Email("agentjur"), RoleNames.AgentBancaire, "JUR"),
            ["hrDCH"] = await fixture.CreateUserAsync(Email("hrdch"), RoleNames.HumanResources, "DCH"),
            ["inactiveAdmin"] = await fixture.CreateUserAsync(Email("inactive"), RoleNames.AdministrateurIT, "AUD"),
            ["agentWithoutEmploye"] = await fixture.CreateUserAsync(Email("noemploye"), RoleNames.AgentBancaire, "AUD")
        };

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Users.SingleAsync(u => u.Id == ids["inactiveAdmin"])).EstActif = false;
        db.Employes.RemoveRange(db.Employes.Where(e => e.UtilisateurId == ids["agentWithoutEmploye"]));
        await db.SaveChangesAsync();

        var loader = scope.ServiceProvider.GetRequiredService<IAccessSubjectLoader>();
        var subjects = new Dictionary<string, AccessSubject>();
        foreach (var (name, id) in ids)
            subjects[name] = (await loader.LoadAsync(id))!;
        return subjects;
    }

    internal static async Task<string> CreateDocumentsAsync(GedFixture fixture)
    {
        var prefix = "M" + Guid.NewGuid().ToString("N")[..8] + "-";
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var category = await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id);
        var author = await db.Employes.FirstAsync();
        var aud = await db.Directions.SingleAsync(d => d.Code == "AUD");
        var jur = await db.Directions.SingleAsync(d => d.Code == "JUR");

        Document New(string key, Direction owner) => new()
        {
            Reference = prefix + key, Titre = key, DatePublication = DateTime.Now, EmployeId = author.Id,
            DirectionId = owner.Id, CategorieId = category.Id, TypeDocumentId = type.Id
        };

        var d1 = New("D1", aud);
        var d2 = New("D2", aud); d2.VisibleParTous = false; d2.DirectionsAutorisees.Add(jur);
        var d3 = New("D3", aud); d3.VisibleParTous = false; d3.DirectionsAutorisees.Add(aud);
        var d4 = New("D4", aud); d4.VisibleParTous = false;
        var d5 = New("D5", aud); d5.EstBloque = true;
        var d6 = New("D6", aud); d6.EstActif = false;
        var d7 = New("D7", aud); d7.Statut = StatutDocument.Archive; d7.DateArchivage = DateTime.Now;
        var d8 = New("D8", jur); d8.Statut = StatutDocument.Archive; d8.DateArchivage = DateTime.Now;
        var d9 = New("D9", jur);
        db.Documents.AddRange(d1, d2, d3, d4, d5, d6, d7, d8, d9);
        await db.SaveChangesAsync();
        return prefix;
    }

    private async Task<(Dictionary<string, Guid> Ids, string Prefix)> CreateDatasetAsync()
    {
        var prefix = await CreateDocumentsAsync(fixture);
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var ids = await db.Documents.Where(d => d.Reference.StartsWith(prefix))
            .ToDictionaryAsync(d => d.Reference[prefix.Length..], d => d.Id);
        return (ids, prefix);
    }

    private static string[] Keys(IEnumerable<Document> documents, string prefix) =>
        documents.Select(d => d.Reference[prefix.Length..]).Order().ToArray();

    [Fact]
    public async Task FilterVisible_matches_the_rules_table()
    {
        var subjects = await CreateSubjectsAsync();
        var (_, prefix) = await CreateDatasetAsync();
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var policy = scope.ServiceProvider.GetRequiredService<IDocumentAccessPolicy>();

        foreach (var (name, expected) in Expected)
        {
            var visible = await policy.FilterVisible(subjects[name], db.Documents.Where(d => d.Reference.StartsWith(prefix))).ToListAsync();
            Assert.True(expected.Visible.Order().SequenceEqual(Keys(visible, prefix)),
                $"{name}: visible expected [{string.Join(",", expected.Visible)}] but was [{string.Join(",", Keys(visible, prefix))}]");
        }
    }

    [Fact]
    public async Task FilterEditable_matches_the_rules_table()
    {
        var subjects = await CreateSubjectsAsync();
        var (_, prefix) = await CreateDatasetAsync();
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var policy = scope.ServiceProvider.GetRequiredService<IDocumentAccessPolicy>();

        foreach (var (name, expected) in Expected)
        {
            var editable = await policy.FilterEditable(subjects[name], db.Documents.Where(d => d.Reference.StartsWith(prefix))).ToListAsync();
            Assert.True(expected.Editable.Order().SequenceEqual(Keys(editable, prefix)),
                $"{name}: editable expected [{string.Join(",", expected.Editable)}] but was [{string.Join(",", Keys(editable, prefix))}]");
        }
    }

    [Fact]
    public async Task EvaluateAsync_and_CanEditAsync_match_the_rules_table_for_every_subject_and_document()
    {
        var subjects = await CreateSubjectsAsync();
        var (ids, _) = await CreateDatasetAsync();
        using var scope = fixture.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<IDocumentAccessPolicy>();

        foreach (var (name, expected) in Expected)
        foreach (var key in AllDocuments)
        {
            var wanted = expected.Granted.Contains(key) ? DocumentAccess.Granted
                : expected.ArchiveRequired.Contains(key) ? DocumentAccess.ArchiveRequestRequired
                : DocumentAccess.NotFound;

            Assert.True(wanted == await policy.EvaluateAsync(subjects[name], ids[key]),
                $"{name} / {key}: expected {wanted}");
            Assert.True(expected.Editable.Contains(key) == await policy.CanEditAsync(subjects[name], ids[key]),
                $"{name} / {key}: CanEdit expected {expected.Editable.Contains(key)}");
            Assert.True((wanted == DocumentAccess.Granted) == await policy.CanViewAsync(subjects[name], ids[key]),
                $"{name} / {key}: CanView");
        }
    }

    [Fact]
    public async Task An_unknown_document_does_not_exist_for_anybody_administrators_included()
    {
        var subjects = await CreateSubjectsAsync();
        using var scope = fixture.Services.CreateScope();
        var policy = scope.ServiceProvider.GetRequiredService<IDocumentAccessPolicy>();

        foreach (var subject in subjects.Values)
            Assert.Equal(DocumentAccess.NotFound, await policy.EvaluateAsync(subject, Guid.NewGuid()));
    }

    [Fact]
    public async Task The_subject_is_read_from_the_database_so_a_role_change_applies_at_once()
    {
        var email = $"switch-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, RoleNames.Editeur, "AUD");
        using var scope = fixture.Services.CreateScope();
        var loader = scope.ServiceProvider.GetRequiredService<IAccessSubjectLoader>();
        Assert.True((await loader.LoadAsync(userId))!.IsEditor);

        // The database changes (what an administrator does when demoting): no cookie is involved anywhere.
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
        var user = (await users.FindByIdAsync(userId))!;
        await users.RemoveFromRoleAsync(user, RoleNames.Editeur);
        await users.AddToRoleAsync(user, RoleNames.AgentBancaire);

        var after = (await loader.LoadAsync(userId))!;
        Assert.False(after.IsEditor);
        Assert.True(after.IsAgent);
        Assert.Null(await loader.LoadAsync("does-not-exist"));
    }
}
