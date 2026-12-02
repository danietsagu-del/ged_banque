using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 1.1 (PR 2), Q6 and Q7: an accepted request grants the EXTRACTED COPY only, checked at every call;
/// an editor of another direction goes through the same request flow as an agent.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class ArchiveCopyAccessTests(GedFixture fixture) : IAsyncLifetime
{
    private static int _nextNumber = 700_000;

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string StorageRoot => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    // The application's own "now" (the test clock, in the production time zone): DateTime.Now follows the machine's time zone,
    // which made the expiry dates below wrong by several hours on a machine far from that zone.
    private DateTime Now => fixture.Factory.Clock.GetLocalNow().DateTime;

    private async Task<(HttpClient Client, Guid EmployeId)> SignInAsync(string role, string direction)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, role, direction);
        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (client, (await db.Employes.SingleAsync(e => e.UtilisateurId == userId)).Id);
    }

    /// <summary>An archived public document of the AUD direction, with an active version whose file exists.</summary>
    private async Task<(Guid DocumentId, Guid VersionId)> ArchivedDocumentAsync()
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var category = await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id);
        var author = await db.Employes.FirstAsync();
        var aud = await db.Directions.SingleAsync(d => d.Code == "AUD");

        var reference = "Q7-" + Guid.NewGuid().ToString("N")[..8];
        var document = new Document
        {
            Reference = reference, Titre = "Archived " + reference, DatePublication = Now, EmployeId = author.Id,
            DirectionId = aud.Id, CategorieId = category.Id, TypeDocumentId = type.Id,
            Statut = StatutDocument.Archive, DateArchivage = Now
        };
        var logical = $"archive/{reference}/f.pdf";
        WriteFile(logical);
        var version = new VersionDocument
        {
            Document = document, NumeroVersion = 1, DateDebutValidite = Now, CheminFichier = logical
        };
        db.Versions.Add(version);
        await db.SaveChangesAsync();
        return (document.Id, version.Id);
    }

    private void WriteFile(string logicalPath)
    {
        var physical = Path.Combine(StorageRoot, logicalPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        File.WriteAllBytes(physical, "%PDF-1.4 copy"u8.ToArray());
    }

    private async Task<Guid> AddRequestAsync(
        Guid documentId, Guid requesterId, StatutDemandeAcces status, DateTime? availableFrom, DateTime? expiresAt)
    {
        var number = Interlocked.Increment(ref _nextNumber);
        var logical = $"temporaire/Demande_{number}/f.pdf";
        WriteFile(logical);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = new DemandeAccesDocument
        {
            DocumentId = documentId, DemandeurId = requesterId, DateDemande = Now, Motif = "test",
            Statut = status, Numero = number, CheminFichierTemporaire = logical,
            DateMiseADisposition = availableFrom, DateExpirationAcces = expiresAt
        };
        db.DemandesAcces.Add(request);
        await db.SaveChangesAsync();
        return request.Id;
    }

    private async Task UpdateDocumentAsync(Guid documentId, Action<Document> change)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        change(await db.Documents.SingleAsync(d => d.Id == documentId));
        await db.SaveChangesAsync();
    }

    private static readonly string[] CopyActions = ["ConsulterCopieDemande", "TelechargerCopieDemande"];

    private static async Task<string> OutcomeAsync(HttpClient client, string action, Guid requestId)
    {
        var response = await client.GetAsync($"/Documents/{action}?demandeId={requestId}");
        return response.StatusCode switch
        {
            HttpStatusCode.OK => "file",
            HttpStatusCode.NotFound => "404",
            HttpStatusCode.Redirect => "redirect:" + response.Headers.Location!.OriginalString,
            _ => response.StatusCode.ToString()
        };
    }

    [Fact]
    public async Task The_copy_is_served_to_its_requester_only_and_only_while_every_condition_holds()
    {
        var (requester, requesterId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var (otherAgent, _) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var (admin, _) = await SignInAsync(RoleNames.AdministrateurIT, "AUD");
        var now = Now;
        var failures = new List<string>();

        async Task Expect(string scenario, HttpClient client, Guid request, string wanted)
        {
            foreach (var action in CopyActions)
            {
                var actual = await OutcomeAsync(client, action, request);
                // The requester is a bank agent: the copy is shown (Consulter), never offered as a download (back to the list).
                var expected = wanted == "file" && action == "TelechargerCopieDemande" ? "redirect:/Documents/MesDemandes" : wanted;
                if (!actual.StartsWith(expected)) failures.Add($"{scenario} / {action}: expected {expected}, got {actual}");
            }
        }

        // Valid request: the requester gets the copy; nobody else does, administrators included.
        var (documentId, _) = await ArchivedDocumentAsync();
        var valid = await AddRequestAsync(documentId, requesterId, StatutDemandeAcces.Acceptee, now, now.AddHours(1));
        await Expect("valid / requester", requester, valid, "file");
        await Expect("valid / other agent", otherAgent, valid, "404");
        await Expect("valid / administrator", admin, valid, "404");

        // The request itself no longer qualifies.
        var (d2, _) = await ArchivedDocumentAsync();
        await Expect("expired", requester, await AddRequestAsync(d2, requesterId, StatutDemandeAcces.Acceptee, now.AddHours(-3), now.AddHours(-1)), "redirect:/Documents/MesDemandes");
        var (d3, _) = await ArchivedDocumentAsync();
        await Expect("accepted without dates (legacy)", requester, await AddRequestAsync(d3, requesterId, StatutDemandeAcces.Acceptee, null, null), "redirect:/Documents/MesDemandes");
        var (d4, _) = await ArchivedDocumentAsync();
        await Expect("refused", requester, await AddRequestAsync(d4, requesterId, StatutDemandeAcces.Refusee, now, now.AddHours(1)), "redirect:/Documents/MesDemandes");
        var (d5, _) = await ArchivedDocumentAsync();
        await Expect("pending", requester, await AddRequestAsync(d5, requesterId, StatutDemandeAcces.EnAttente, null, null), "redirect:/Documents/MesDemandes");

        // The document changed after the acceptance.
        foreach (var (scenario, change) in new (string, Action<Document>)[]
        {
            ("document blocked", d => d.EstBloque = true),
            ("document inactive", d => d.EstActif = false),
            ("document no longer archived", d => { d.Statut = StatutDocument.EnCours; d.DateArchivage = null; }),
            ("document restricted to another direction", d => d.VisibleParTous = false)
        })
        {
            var (id, _) = await ArchivedDocumentAsync();
            var request = await AddRequestAsync(id, requesterId, StatutDemandeAcces.Acceptee, now, now.AddHours(1));
            await Expect(scenario + " (before)", requester, request, "file");
            await UpdateDocumentAsync(id, change);
            await Expect(scenario, requester, request, "404");
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public async Task A_valid_request_opens_the_copy_only_never_the_document_or_its_original_version()
    {
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var (documentId, versionId) = await ArchivedDocumentAsync();
        var now = Now;
        var request = await AddRequestAsync(documentId, agentId, StatutDemandeAcces.Acceptee, now, now.AddHours(1));

        var details = await agent.GetAsync($"/Documents/Details/{documentId}");
        var html = await details.Content.ReadAsStringAsync();
        Assert.Contains("modalAccesArchive", html);
        Assert.Contains($"demandeId={request}", html);   // the copy is offered

        foreach (var action in new[] { "Telecharger", "Previsualiser", "PrevisualiserFlux" })
        {
            var response = await agent.GetAsync($"/Documents/{action}?versionId={versionId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType); // the archive page, never the file
        }
    }

    [Fact]
    public async Task Q7_an_editor_of_another_direction_files_a_request_and_gets_the_copy_only_until_it_expires()
    {
        var (editor, editorId) = await SignInAsync(RoleNames.Editeur, "JUR");
        var (documentId, versionId) = await ArchivedDocumentAsync();

        // 1. Opening the archived document of another direction asks for a request.
        var page = await (await editor.GetAsync($"/Documents/Details/{documentId}")).Content.ReadAsStringAsync();
        Assert.Contains("modalAccesArchive", page);
        Assert.Equal("text/html", (await editor.GetAsync($"/Documents/Telecharger?versionId={versionId}")).Content.Headers.ContentType?.MediaType);

        // 2. The editor files the request.
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var post = await editor.PostAsync("/Documents/DemandeAcces", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["DocumentId"] = documentId.ToString(), ["Motif"] = "Audit de conformité", ["__RequestVerificationToken"] = token
        }));
        Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);

        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var created = await db.DemandesAcces.SingleAsync(d => d.DocumentId == documentId && d.DemandeurId == editorId);
            Assert.Equal(StatutDemandeAcces.EnAttente, created.Statut);

            // 3. Accepted by an administrator (the extraction itself is covered by the recovery service tests).
            var now = Now;
            created.Statut = StatutDemandeAcces.Acceptee;
            created.DateMiseADisposition = now;
            created.DateExpirationAcces = now.AddHours(1);
            created.CheminFichierTemporaire = $"temporaire/Demande_{created.Numero}/f.pdf";
            WriteFile(created.CheminFichierTemporaire);
            await db.SaveChangesAsync();

            // 4. The copy only: the page offers it, the source file stays closed.
            var after = await (await editor.GetAsync($"/Documents/Details/{documentId}")).Content.ReadAsStringAsync();
            Assert.Contains($"demandeId={created.Id}", after);
            Assert.Equal("text/html", (await editor.GetAsync($"/Documents/Telecharger?versionId={versionId}")).Content.Headers.ContentType?.MediaType);
            var copy = await editor.GetAsync($"/Documents/TelechargerCopieDemande?demandeId={created.Id}");
            Assert.Equal(HttpStatusCode.OK, copy.StatusCode);
            Assert.Equal("attachment", copy.Content.Headers.ContentDisposition?.DispositionType); // the copy is a download, with the safe headers
            Assert.Equal("nosniff", copy.Headers.GetValues("X-Content-Type-Options").Single());

            // 5. Expiry: the copy is refused at once, and the page asks for a new request.
            created.DateExpirationAcces = Now.AddDays(-1); // expired yesterday, by the application's clock
            await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Redirect, (await editor.GetAsync($"/Documents/TelechargerCopieDemande?demandeId={created.Id}")).StatusCode);
            var expired = await (await editor.GetAsync($"/Documents/Details/{documentId}")).Content.ReadAsStringAsync();
            Assert.DoesNotContain($"demandeId={created.Id}", expired);
            Assert.Contains("Envoyer une nouvelle demande", expired);
        }
    }

    [Fact]
    public async Task The_editor_of_the_documents_own_direction_and_administrators_need_no_request()
    {
        var (editor, _) = await SignInAsync(RoleNames.Editeur, "AUD");
        var (admin, _) = await SignInAsync(RoleNames.AdministrateurIT, "JUR");
        var (documentId, versionId) = await ArchivedDocumentAsync();

        foreach (var client in new[] { editor, admin })
        {
            var details = await (await client.GetAsync($"/Documents/Details/{documentId}")).Content.ReadAsStringAsync();
            Assert.DoesNotContain("modalAccesArchive", details);
            Assert.Equal("application/pdf", (await client.GetAsync($"/Documents/Telecharger?versionId={versionId}")).Content.Headers.ContentType?.MediaType);

            // No request is created for someone who can open the document directly.
            var token = Regex.Match(details, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var post = await client.PostAsync("/Documents/DemandeAcces", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["DocumentId"] = documentId.ToString(), ["Motif"] = "inutile", ["__RequestVerificationToken"] = token
            }));
            Assert.Equal(HttpStatusCode.Redirect, post.StatusCode);
        }

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.DemandesAcces.AnyAsync(d => d.DocumentId == documentId));
    }
}
