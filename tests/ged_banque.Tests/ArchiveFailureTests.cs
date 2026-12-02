using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 2.1, injected failures: whatever fails (a file move, the save, the ZIP), the files and the database stay consistent
/// with each other, and an access request is never closed by an operation that did not complete.
/// </summary>
public sealed class ArchiveFailureTests
{
    private static readonly byte[] Content = "%PDF-1.4 failure injection"u8.ToArray();

    /// <summary>Refuses the first save in which a document is being modified (the archiving/unarchiving save), after the files moved.</summary>
    private sealed class FailFirstDocumentUpdate : SaveChangesInterceptor
    {
        private int _failed;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var updating = eventData.Context!.ChangeTracker.Entries<Document>().Any(e => e.State == EntityState.Modified);
            if (updating && Interlocked.Exchange(ref _failed, 1) == 0) throw new DbUpdateException("simulated failure of the save");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class FailingZipService : IArchiveZipService
    {
        public Task<ResultatArchiveZip> CreerPourArchivageMasseAsync(IReadOnlyCollection<Document> documents, Guid? typeDocumentId, Guid? employeId, CancellationToken ct = default, string? baseName = null) =>
            throw new IOException("simulated ZIP failure");

        public Task<IReadOnlyList<EntreeArchiveZip>> RetrouverEntreesParDocumentAsync(Guid documentId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EntreeArchiveZip>>([]);
    }

    private sealed record Setup(IsolatedHost Host, HttpClient Client, string Token);

    private static async Task<Setup> StartAsync(Action<IServiceCollection>? configure = null)
    {
        var host = await IsolatedHost.CreateAsync(configureServices: configure);
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        return new Setup(host, client, Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    }

    /// <summary>A Note de service with one active version whose file really exists, in document/ or archive/.</summary>
    private static async Task<Guid> SeedAsync(IsolatedHost host, string reference, bool archived)
    {
        await using var db = host.NewContext();
        var user = (await db.Employes.FirstAsync()).Id;
        var document = new Document
        {
            Reference = reference, Titre = "t", DirectionId = (await db.Directions.FirstAsync()).Id,
            CategorieId = (await db.Categories.FirstAsync(c => c.TypeDocument.CodeReference == "NSE")).Id,
            TypeDocumentId = (await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE")).Id,
            EmployeId = user, DatePublication = DateTime.Now, EstActif = true, VisibleParTous = true,
            Statut = archived ? StatutDocument.Archive : StatutDocument.EnCours, DateArchivage = archived ? DateTime.Now : null,
            ArchivedVia = archived ? ArchivedVia.Single : ArchivedVia.None
        };
        var space = archived ? "archive" : "document";
        var logical = $"{space}/{document.Id}/f.pdf";
        Directory.CreateDirectory(Path.Combine(host.Root, space, document.Id.ToString()));
        await File.WriteAllBytesAsync(Path.Combine(host.Root, logical.Replace('/', Path.DirectorySeparatorChar)), Content);
        document.Versions.Add(new VersionDocument { NumeroVersion = 1, CheminFichier = logical, EstActive = true, DateDebutValidite = DateTime.Now, SizeBytes = Content.Length });
        db.Documents.Add(document);
        await db.SaveChangesAsync();
        return document.Id;
    }

    private static string Physical(IsolatedHost host, string space, Guid id) => Path.Combine(host.Root, space, id.ToString(), "f.pdf");

    // Where ARCHIVING puts the file of a seeded document: named after its reference and title ("AF-1 - t (v1).pdf").
    private static string ArchivedFile(IsolatedHost host, Guid id)
    {
        using var db = host.NewContext();
        var document = db.Documents.AsNoTracking().Single(d => d.Id == id);
        var name = ArchiveNaming.DocumentFileName(document, new VersionDocument { NumeroVersion = 1, CheminFichier = "f.pdf" });
        return Path.Combine(host.Root, "archive", id.ToString(), name);
    }

    private static Task<HttpResponseMessage> Post(Setup s, string url, params (string, string)[] fields) =>
        s.Client.PostAsync(url, new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", s.Token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))));

    [Fact]
    public async Task A_move_that_fails_leaves_the_document_in_progress_and_its_file_where_it_was()
    {
        var s = await StartAsync();
        await using var _ = s.Host;
        var id = await SeedAsync(s.Host, "AF-1", archived: false);
        Directory.CreateDirectory(Path.Combine(s.Host.Root, "archive", id.ToString()));
        await File.WriteAllTextAsync(ArchivedFile(s.Host, id), "something already there"); // the move cannot overwrite

        await Post(s, $"/Documents/Archiver/{id}");

        await using var db = s.Host.NewContext();
        var document = await db.Documents.AsNoTracking().Include(d => d.Versions).SingleAsync(d => d.Id == id);
        Assert.Equal(StatutDocument.EnCours, document.Statut);
        Assert.Null(document.DateArchivage);
        Assert.StartsWith("document/", document.Versions.Single().CheminFichier);
        Assert.Equal(Content, await File.ReadAllBytesAsync(Physical(s.Host, "document", id)));          // still readable where the row says
        Assert.Equal("something already there", await File.ReadAllTextAsync(ArchivedFile(s.Host, id))); // never overwritten
        Assert.False(await db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.ArchivageDocument && a.Resultat == ResultatAudit.Succes));
    }

    [Fact]
    public async Task A_save_that_fails_after_the_move_puts_the_file_back()
    {
        var failing = new FailFirstDocumentUpdate();
        var s = await StartAsync(services => services.ConfigureDbContext<ApplicationDbContext>(o => o.AddInterceptors(failing)));
        await using var _ = s.Host;
        var id = await SeedAsync(s.Host, "AF-2", archived: false);

        await Post(s, $"/Documents/Archiver/{id}");

        await using var db = s.Host.NewContext();
        var document = await db.Documents.AsNoTracking().Include(d => d.Versions).SingleAsync(d => d.Id == id);
        Assert.Equal(StatutDocument.EnCours, document.Statut);
        Assert.StartsWith("document/", document.Versions.Single().CheminFichier);
        Assert.True(File.Exists(Physical(s.Host, "document", id)), "the moved file must be moved back");
        Assert.False(File.Exists(ArchivedFile(s.Host, id)), "no copy may stay in archive/");
        Assert.False(await db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.ArchivageDocument && a.Resultat == ResultatAudit.Succes));
    }

    [Fact]
    public async Task A_failed_unarchiving_leaves_the_document_archived_and_its_access_requests_untouched()
    {
        var s = await StartAsync();
        await using var _ = s.Host;
        var id = await SeedAsync(s.Host, "AF-3", archived: true);
        Guid requestId;
        await using (var db = s.Host.NewContext())
        {
            var requester = (await db.Employes.FirstAsync()).Id;
            var now = s.Host.Factory.Clock.GetLocalNow().DateTime; // the application's clock, never the machine's time zone
            var request = new DemandeAccesDocument
            {
                DocumentId = id, DemandeurId = requester, DateDemande = now, Motif = "m", Statut = StatutDemandeAcces.Acceptee,
                Numero = 77, DateMiseADisposition = now, DateExpirationAcces = now.AddHours(5)
            };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            requestId = request.Id;
        }

        Directory.CreateDirectory(Path.Combine(s.Host.Root, "document", id.ToString()));
        await File.WriteAllTextAsync(Physical(s.Host, "document", id), "blocks the move back");

        await Post(s, $"/Documents/Desarchiver/{id}");

        await using var check = s.Host.NewContext();
        Assert.Equal(StatutDocument.Archive, (await check.Documents.AsNoTracking().SingleAsync(d => d.Id == id)).Statut);
        Assert.Equal(StatutDemandeAcces.Acceptee, (await check.DemandesAcces.AsNoTracking().SingleAsync(r => r.Id == requestId)).Statut);
        Assert.True(File.Exists(Physical(s.Host, "archive", id)));
    }

    [Fact]
    public async Task A_ZIP_failure_leaves_the_documents_archived_with_their_files_in_archive_and_no_ZIP_row()
    {
        var s = await StartAsync(services => { services.RemoveAll<IArchiveZipService>(); services.AddScoped<IArchiveZipService, FailingZipService>(); });
        await using var _ = s.Host;
        var ok1 = await SeedAsync(s.Host, "AF-4", archived: false);
        var ok2 = await SeedAsync(s.Host, "AF-5", archived: false);
        var blocked = await SeedAsync(s.Host, "AF-6", archived: false);
        Directory.CreateDirectory(Path.Combine(s.Host.Root, "archive", blocked.ToString()));
        await File.WriteAllTextAsync(ArchivedFile(s.Host, blocked), "blocks this one's move");

        var response = await Post(s, "/espace/notes-de-service/ExecuterArchivageMasse",
            ("documentsSelectionnes", ok1.ToString()), ("documentsSelectionnes", ok2.ToString()), ("documentsSelectionnes", blocked.ToString()));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode); // handled: no 500

        await using var db = s.Host.NewContext();
        foreach (var id in new[] { ok1, ok2 })
        {
            var document = await db.Documents.AsNoTracking().Include(d => d.Versions).SingleAsync(d => d.Id == id);
            Assert.Equal(StatutDocument.Archive, document.Statut);
            Assert.StartsWith("archive/", document.Versions.Single().CheminFichier);
            Assert.True(File.Exists(ArchivedFile(s.Host, id)));
            Assert.False(File.Exists(Physical(s.Host, "document", id)));
        }

        // The document whose move failed is untouched, and the others did not depend on it.
        var untouched = await db.Documents.AsNoTracking().Include(d => d.Versions).SingleAsync(d => d.Id == blocked);
        Assert.Equal(StatutDocument.EnCours, untouched.Statut);
        Assert.True(File.Exists(Physical(s.Host, "document", blocked)));
        Assert.Equal(0, await db.ArchivesZip.CountAsync());
        Assert.Equal(0, await db.EntreesArchiveZip.CountAsync());
    }

    // ---- Plan 1.8: no technical detail on screen, an incident reference instead; the success banner shows after the redirect ----

    private sealed class ThrowingImport : System.Reflection.DispatchProxy
    {
        // ActAs and ConfineTo only scope the request (called before the action's try block): the failure is the import's own work.
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name is nameof(IImportDocumentsService.ActAs) or nameof(IImportDocumentsService.ConfineTo)
                ? null
                : throw new IOException(@"C:\secret\share\leak-of-a-physical-path.csv could not be read");
    }

    [Fact]
    public async Task A_failure_shows_a_generic_French_message_with_an_incident_reference_never_the_exception_text()
    {
        var s = await StartAsync(services =>
        {
            services.RemoveAll<IImportDocumentsService>();
            services.AddScoped(_ => System.Reflection.DispatchProxy.Create<IImportDocumentsService, ThrowingImport>());
        });
        await using var _ = s.Host;
        var form = new MultipartFormDataContent { { new StringContent(s.Token), "__RequestVerificationToken" } };
        form.Add(new ByteArrayContent("Reference;Titre"u8.ToArray()), "fichierSource", "import.csv");

        var response = await s.Client.PostAsync("/espace/notes-de-service/AnalyserImport", form);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());

        // Either the in-page message ("référence d'incident") or, when the failure is outside a handled block, the generic error page with its identifier.
        Assert.True(html.Contains("référence d'incident") || (html.Contains("Une erreur est survenue") && html.Contains("Identifiant")), "no generic message with a reference");
        Assert.DoesNotContain("leak-of-a-physical-path", html);
        Assert.DoesNotContain("secret", html);
        Assert.DoesNotContain("could not be read", html);
    }

    [Fact]
    public async Task The_success_banner_is_shown_on_the_page_the_user_lands_on_after_archiving()
    {
        var s = await StartAsync();
        await using var _ = s.Host;
        var id = await SeedAsync(s.Host, "AF-BANNER", archived: false);

        var response = await Post(s, $"/Documents/Archiver/{id}");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var landing = await s.Client.GetAsync(response.Headers.Location);

        var html = WebUtility.HtmlDecode(await landing.Content.ReadAsStringAsync());
        Assert.Contains("AF-BANNER", html);
        Assert.Contains("a été archivé", html);
    }

    // ---- Plan 1.9: a download in progress when the copy expires and the purge runs still finishes ----

    [Fact]
    public async Task A_download_in_progress_finishes_when_the_copy_expires_and_the_purge_runs()
    {
        var s = await StartAsync();
        await using var _ = s.Host;
        var id = await SeedAsync(s.Host, "AF-STREAM", archived: true);
        var logical = "temporaire/Demande_5/copy.pdf";
        var content = new byte[3 * 1024 * 1024];
        Random.Shared.NextBytes(content);
        Directory.CreateDirectory(Path.Combine(s.Host.Root, "temporaire", "Demande_5"));
        await File.WriteAllBytesAsync(Path.Combine(s.Host.Root, "temporaire", "Demande_5", "copy.pdf"), content);

        Guid requestId;
        await using (var db = s.Host.NewContext())
        {
            // Expired one minute ago by the application's clock: by the machine's DateTime.Now it was still valid on a machine east
            // of the production time zone.
            var now = s.Host.Factory.Clock.GetLocalNow().DateTime;
            var request = new DemandeAccesDocument
            {
                DocumentId = id, DemandeurId = (await db.Employes.FirstAsync()).Id, DateDemande = now.AddDays(-2), Motif = "m", Statut = StatutDemandeAcces.Acceptee, Numero = 5,
                DateMiseADisposition = now.AddDays(-2), DateExpirationAcces = now.AddMinutes(-1), CheminFichierTemporaire = logical
            };
            db.DemandesAcces.Add(request);
            await db.SaveChangesAsync();
            requestId = request.Id;
        }

        var storage = s.Host.Services.GetRequiredService<IStockageFichiers>();
        var received = new MemoryStream();
        await using (var download = storage.OuvrirLecture(logical)) // the browser is already receiving the file
        {
            var buffer = new byte[64 * 1024];
            received.Write(buffer, 0, await download.ReadAsync(buffer));

            using (var scope = s.Host.Services.CreateScope())
                Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IRecuperationArchiveService>().PurgerCopiesExpireesAsync());

            await download.CopyToAsync(received); // the rest still arrives
        }

        Assert.Equal(content.Length, received.Length);
        Assert.False(File.Exists(Path.Combine(s.Host.Root, "temporaire", "Demande_5", "copy.pdf"))); // gone once the last reader let go
        await using var check = s.Host.NewContext();
        Assert.Null((await check.DemandesAcces.AsNoTracking().SingleAsync(r => r.Id == requestId)).CheminFichierTemporaire);
    }
}
