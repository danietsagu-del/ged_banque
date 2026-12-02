using System.Net;
using System.Net.Http.Headers;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The preview stream displays PDF and images only, and every read of a stored file is in the audit journal: a request that
/// starts a read (no Range, or a range from byte 0) is recorded, and a follow-up range request is covered by an identical line
/// of the same person within <see cref="ReadAudit.Window"/>, or recorded itself. Skipping the first bytes never escapes it.
/// </summary>
[Collection(GedCollection.Name)]
public sealed class ReadAuditAndPreviewStreamTests(GedFixture fixture) : IAsyncLifetime
{
    private static int _nextNumber = 800_000;

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string StorageRoot => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private DateTime Now => fixture.Factory.Clock.GetLocalNow().DateTime;

    private static readonly string[] Displayable = [".pdf", ".png", ".jpg", ".jpeg", ".gif"];
    private static readonly string[] NotDisplayable = [".doc", ".docx", ".xls", ".xlsx", ".mp3", ".mp4", ".wav", ".bin"];

    private async Task<(HttpClient Client, Guid? EmployeId)> SignInAsync(string role, string direction, bool withoutEmploye = false)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        var userId = await fixture.CreateUserAsync(email, role, direction);
        Guid? employeId;
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var employe = await db.Employes.SingleAsync(e => e.UtilisateurId == userId);
            employeId = employe.Id;
            if (withoutEmploye)
            {
                db.Employes.Remove(employe);
                await db.SaveChangesAsync();
                employeId = null;
            }
        }

        var client = fixture.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return (client, employeId);
    }

    private void WriteFile(string logicalPath)
    {
        var physical = Path.Combine(StorageRoot, logicalPath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
        File.WriteAllBytes(physical, "%PDF-1.4 some file content"u8.ToArray());
    }

    /// <summary>Points the version at a file of the given extension (the stored name decides the served type).</summary>
    private async Task SetFileAsync(Guid versionId, string extension)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var version = await db.Versions.Include(v => v.Document).SingleAsync(v => v.Id == versionId);
        version.CheminFichier = $"document/{version.Document.Reference}/f{extension}";
        WriteFile(version.CheminFichier);
        await db.SaveChangesAsync();
    }

    private async Task<int> AuditLinesAsync(Guid documentId, TypeActionAudit type, Guid? employeId)
    {
        using var scope = fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs
            .CountAsync(a => a.DocumentId == documentId && a.TypeAction == type && a.EmployeId == employeId);
    }

    private async Task<int> UnauthorizedAnomaliesAsync(Guid documentId, Guid? employeId)
    {
        using var scope = fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AnomaliesLog
            .CountAsync(a => a.DocumentId == documentId && a.TypeAnomalie == TypeAnomalie.AccesNonAutorise && a.EmployeId == employeId);
    }

    private async Task AddAuditLineAsync(Guid documentId, Guid employeId, TypeActionAudit type, string details, DateTime at)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AuditLogs.Add(new AuditLog
        {
            DateHeure = at, EmployeId = employeId, Acteur = "test", TypeAction = type, DocumentId = documentId, Cible = "test",
            Details = details
        });
        await db.SaveChangesAsync();
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, long? rangeFrom = null, long? rangeTo = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (rangeFrom.HasValue) request.Headers.Range = new RangeHeaderValue(rangeFrom, rangeTo);
        return await client.SendAsync(request);
    }

    private static async Task GetWithIfRangeAsync(HttpClient client, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(5, null);
        request.Headers.TryAddWithoutValidation("If-Range", "\"not-the-current-version\"");
        var response = await client.SendAsync(request);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent, $"If-Range read: {(int)response.StatusCode}");
    }

    [Fact]
    public async Task The_preview_stream_displays_pdf_and_images_only_and_records_an_agent_asking_for_another_type()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var (editor, editorId) = await SignInAsync(RoleNames.Editeur, "AUD");
        var versionId = data.Versions["D1"];
        var documentId = data.Documents["D1"];
        var stream = $"/Documents/PrevisualiserFlux?versionId={versionId}";
        var failures = new List<string>();

        foreach (var extension in Displayable)
        {
            await SetFileAsync(versionId, extension);
            var response = await agent.GetAsync(stream);
            if (response.StatusCode != HttpStatusCode.OK) failures.Add($"agent {extension}: expected 200, got {(int)response.StatusCode}");
            else if (response.Content.Headers.ContentType?.MediaType is not ("application/pdf" or "image/png" or "image/jpeg" or "image/gif"))
                failures.Add($"agent {extension}: served as {response.Content.Headers.ContentType?.MediaType}");
            else if (response.Content.Headers.ContentDisposition?.DispositionType != "inline")
                failures.Add($"agent {extension}: not inline");
        }

        Assert.Equal(0, await UnauthorizedAnomaliesAsync(documentId, agentId));

        foreach (var extension in NotDisplayable)
        {
            await SetFileAsync(versionId, extension);
            foreach (var (name, client) in new[] { ("agent", agent), ("editor", editor) })
            {
                var response = await client.GetAsync(stream);
                if (response.StatusCode != HttpStatusCode.NotFound)
                    failures.Add($"{name} {extension}: expected 404, got {(int)response.StatusCode} {response.Content.Headers.ContentType?.MediaType}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));

        // The agent may not download: the attempt is recorded (once per hour, as every unauthorized access). The editor may, and
        // still gets the file the normal way, as a download.
        Assert.Equal(1, await UnauthorizedAnomaliesAsync(documentId, agentId));
        Assert.Equal(0, await UnauthorizedAnomaliesAsync(documentId, editorId));
        var download = await editor.GetAsync($"/Documents/Telecharger?versionId={versionId}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
    }

    [Fact]
    public async Task A_preview_is_recorded_once_and_a_direct_call_to_its_stream_is_recorded_too()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "AUD");
        var page = $"/Documents/Previsualiser?versionId={data.Versions["D1"]}";
        var stream = $"/Documents/PrevisualiserFlux?versionId={data.Versions["D1"]}";
        var d1 = data.Documents["D1"];

        // The page, then the frame loading the stream, then a viewer fetching pieces: one line.
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(page)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(agent, stream)).StatusCode);
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(agent, stream, 5)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(d1, TypeActionAudit.ConsultationDocument, agentId));

        // Opening the preview page again is a new reading.
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync(page)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(d1, TypeActionAudit.ConsultationDocument, agentId));

        // The stream of another document called directly, without its page, even from byte 1: recorded, then covered.
        var stream9 = $"/Documents/PrevisualiserFlux?versionId={data.Versions["D9"]}";
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(agent, stream9, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(agent, stream9)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(data.Documents["D9"], TypeActionAudit.ConsultationDocument, agentId));
    }

    [Fact]
    public async Task A_download_that_skips_the_first_bytes_is_recorded_and_a_line_covers_its_follow_ups_for_the_window_only()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (editor, editorId) = await SignInAsync(RoleNames.Editeur, "AUD");
        var d1 = data.Documents["D1"];
        var url = $"/Documents/Telecharger?versionId={data.Versions["D1"]}";

        // From byte 1, with no earlier line: recorded. A follow-up: covered.
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, url, 1)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, editorId));
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, url, 5)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, editorId));

        // A range from byte 0 is a download of its own (unchanged rule).
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, url, 0, 3)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, editorId));

        // A Range the server ignores is answered with the whole file: it is a download of its own, never covered.
        using (var malformed = new HttpRequestMessage(HttpMethod.Get, url))
        {
            malformed.Headers.TryAddWithoutValidation("Range", "bytes=abc");
            var whole = await editor.SendAsync(malformed);
            Assert.Equal(HttpStatusCode.OK, whole.StatusCode);
        }
        Assert.Equal(3, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, editorId));

        // With an If-Range, the server may answer with the whole file: a read of its own too.
        await GetWithIfRangeAsync(editor, url);
        Assert.Equal(4, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, editorId));

        // The window: an identical line of 29 minutes ago covers a follow-up; one of 31 minutes ago does not.
        const string details = "Téléchargement de la version v1.";
        var d3 = data.Documents["D3"];
        await AddAuditLineAsync(d3, editorId!.Value, TypeActionAudit.TelechargementDocument, details, Now - ReadAudit.Window + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, $"/Documents/Telecharger?versionId={data.Versions["D3"]}", 5)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(d3, TypeActionAudit.TelechargementDocument, editorId));

        var d9 = data.Documents["D9"];
        await AddAuditLineAsync(d9, editorId.Value, TypeActionAudit.TelechargementDocument, details, Now - ReadAudit.Window - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, $"/Documents/Telecharger?versionId={data.Versions["D9"]}", 5)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(d9, TypeActionAudit.TelechargementDocument, editorId));

        // A line of another action, or another version's text, does not cover a follow-up either.
        var d7 = data.Documents["D7"];
        await AddAuditLineAsync(d7, editorId.Value, TypeActionAudit.ConsultationDocument, details, Now);
        await AddAuditLineAsync(d7, editorId.Value, TypeActionAudit.TelechargementDocument, "Téléchargement de la version v2.", Now);
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, $"/Documents/Telecharger?versionId={data.Versions["D7"]}", 5)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(d7, TypeActionAudit.TelechargementDocument, editorId));
    }

    [Fact]
    public async Task Another_persons_line_never_covers_a_read_and_without_an_employe_every_request_is_recorded()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (editor, editorId) = await SignInAsync(RoleNames.Editeur, "AUD");
        var (other, otherId) = await SignInAsync(RoleNames.Editeur, "AUD");
        var (admin, _) = await SignInAsync(RoleNames.AdministrateurIT, "AUD", withoutEmploye: true);
        var d1 = data.Documents["D1"];
        var url = $"/Documents/Telecharger?versionId={data.Versions["D1"]}";

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(editor, url)).StatusCode);
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(other, url, 5)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, editorId));
        Assert.Equal(1, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, otherId));

        // An administrator without an Employe: the line carries no person, so it can cover nobody, not even them.
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(admin, url, 5)).StatusCode);
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(admin, url, 7)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(d1, TypeActionAudit.TelechargementDocument, null));
    }

    // --- The copy of an accepted access request ------------------------------------------------------------------------------

    private async Task<Guid> ArchivedDocumentAsync()
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var category = await db.Categories.FirstAsync(c => c.TypeDocumentId == type.Id);
        var author = await db.Employes.FirstAsync();
        var aud = await db.Directions.SingleAsync(d => d.Code == "AUD");

        var reference = "RA-" + Guid.NewGuid().ToString("N")[..8];
        var document = new Document
        {
            Reference = reference, Titre = "Archived " + reference, DatePublication = Now, EmployeId = author.Id,
            DirectionId = aud.Id, CategorieId = category.Id, TypeDocumentId = type.Id,
            Statut = StatutDocument.Archive, DateArchivage = Now
        };
        var logical = $"archive/{reference}/f.pdf";
        WriteFile(logical);
        db.Versions.Add(new VersionDocument { Document = document, NumeroVersion = 1, DateDebutValidite = Now, CheminFichier = logical });
        await db.SaveChangesAsync();
        return document.Id;
    }

    private async Task<Guid> AcceptedRequestAsync(Guid documentId, Guid requesterId)
    {
        var number = Interlocked.Increment(ref _nextNumber);
        var logical = $"temporaire/Demande_{number}/f.pdf";
        WriteFile(logical);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var request = new DemandeAccesDocument
        {
            DocumentId = documentId, DemandeurId = requesterId, DateDemande = Now, Motif = "test",
            Statut = StatutDemandeAcces.Acceptee, Numero = number, CheminFichierTemporaire = logical,
            DateMiseADisposition = Now, DateExpirationAcces = Now.AddHours(1)
        };
        db.DemandesAcces.Add(request);
        await db.SaveChangesAsync();
        return request.Id;
    }

    [Fact]
    public async Task Reading_the_copy_of_a_request_from_byte_1_is_recorded_whether_it_is_shown_or_downloaded()
    {
        // Shown to a bank agent (who never downloads).
        var (agent, agentId) = await SignInAsync(RoleNames.AgentBancaire, "JUR");
        var shownDocument = await ArchivedDocumentAsync();
        var shown = $"/Documents/ConsulterCopieDemande?demandeId={await AcceptedRequestAsync(shownDocument, agentId!.Value)}";
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(agent, shown, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(agent, shown, 5)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(shownDocument, TypeActionAudit.ConsultationDocument, agentId));
        Assert.Equal(HttpStatusCode.OK, (await GetAsync(agent, shown)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(shownDocument, TypeActionAudit.ConsultationDocument, agentId));
        await GetWithIfRangeAsync(agent, shown);
        Assert.Equal(3, await AuditLinesAsync(shownDocument, TypeActionAudit.ConsultationDocument, agentId));

        // Downloaded by an editor of another direction (who files a request like an agent for an archived document).
        var (editor, editorId) = await SignInAsync(RoleNames.Editeur, "JUR");
        var downloadedDocument = await ArchivedDocumentAsync();
        var downloaded = $"/Documents/TelechargerCopieDemande?demandeId={await AcceptedRequestAsync(downloadedDocument, editorId!.Value)}";
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, downloaded, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, downloaded, 5)).StatusCode);
        Assert.Equal(1, await AuditLinesAsync(downloadedDocument, TypeActionAudit.TelechargementDocument, editorId));
        Assert.Equal(HttpStatusCode.PartialContent, (await GetAsync(editor, downloaded, 0, 3)).StatusCode);
        Assert.Equal(2, await AuditLinesAsync(downloadedDocument, TypeActionAudit.TelechargementDocument, editorId));
        await GetWithIfRangeAsync(editor, downloaded);
        Assert.Equal(3, await AuditLinesAsync(downloadedDocument, TypeActionAudit.TelechargementDocument, editorId));
    }
}
