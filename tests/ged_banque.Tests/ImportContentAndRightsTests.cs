using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// An import is an upload from the file server: the file goes through the upload gate (content, Office container, antivirus), the
/// archived status and the author column follow the rights of the person who imports, and no junction leads out of the import root.
/// </summary>
public sealed class ImportContentAndRightsTests
{
    private const string Header = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n";
    private static readonly byte[] PdfBytes = "%PDF-1.4 historical"u8.ToArray();

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ged_import_rights_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Pdf(string root, string relative)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, PdfBytes);
    }

    private static Task<IsolatedHost> HostAsync(string root, IAntivirusScanner? scanner = null) =>
        IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = root, ["Security:AlertEmail"] = "securite@africagoldenbank.com" },
            scanner is null ? null : services => { services.RemoveAll<IAntivirusScanner>(); services.AddSingleton<IAntivirusScanner>(scanner); });

    private static async Task<AccessSubject> SubjectAsync(IsolatedHost host, string role, string direction)
    {
        var userId = await GedFixture.CreateUserAsync(host.Services, $"imp-{Guid.NewGuid():N}@africagoldenbank.com", role, direction);
        using var scope = host.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IAccessSubjectLoader>().LoadAsync(userId))!;
    }

    private static async Task<string> SourceAsync(IImportDocumentsService import, string csv)
    {
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Header + csv));
        return await import.EnregistrerSourceAsync(new FormFile(stream, 0, stream.Length, "f", "import.csv"));
    }

    /// <summary>One request = one scope: the analysis of <paramref name="csv"/> as <paramref name="importer"/> (null = ActAs never called).</summary>
    private static async Task<ResultatAnalyseImportViewModel> AnalyseAsync(IsolatedHost host, AccessSubject? importer, string csv)
    {
        using var scope = host.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        if (importer != null) import.ActAs(importer);
        var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        return await import.AnalyserAsync(await SourceAsync(import, csv), type.Id);
    }

    private static async Task<ResultatExecutionImportViewModel> ImportAsync(IsolatedHost host, AccessSubject? importer, string csv)
    {
        using var scope = host.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        if (importer != null) import.ActAs(importer);
        var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        return await import.ImporterLignesValidesAsync(await SourceAsync(import, csv), type.Id, importer?.EmployeId ?? Guid.Empty);
    }

    private static LigneImportViewModel Line(ResultatAnalyseImportViewModel analysis, string reference) => analysis.Lignes.Single(l => l.Reference == reference);

    [Fact]
    public async Task The_archived_status_and_the_author_column_follow_the_rights_of_the_person_who_imports()
    {
        var root = NewRoot();
        foreach (var name in new[] { "a", "b", "c", "d", "e" }) Pdf(root, name + ".pdf");
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;

        var admin = await SubjectAsync(host, RoleNames.AdministrateurIT, "AUD");
        var editorAud = await SubjectAsync(host, RoleNames.Editeur, "AUD");
        var editorJur = await SubjectAsync(host, RoleNames.Editeur, "JUR");
        var humanResources = await SubjectAsync(host, RoleNames.HumanResources, "DCH");
        var named = await SubjectAsync(host, RoleNames.Editeur, "JUR");
        string matricule;
        await using (var db = host.NewContext())
            matricule = await db.Employes.Where(e => e.Id == named.EmployeId).Select(e => e.Matricule).SingleAsync();

        string csv = "X-ARCH;t;Autre;AUD;01/01/2020;Archivé;;a.pdf;\r\n" +
                     $"X-AUTH;t;Autre;AUD;01/01/2020;En ligne;{matricule};b.pdf;\r\n" +
                     "X-NOBODY;t;Autre;AUD;01/01/2020;En ligne;Personne Inconnue;c.pdf;\r\n" +
                     "X-PLAIN;t;Autre;AUD;01/01/2020;En ligne;;d.pdf;\r\n";

        // Without ActAs the import is closed: no archived document, no author from the file (the line stays valid, with a warning).
        var closed = await AnalyseAsync(host, null, csv);
        Assert.Equal(StatutLigneImport.Erreur, Line(closed, "X-ARCH").StatutLigne);
        Assert.Contains("vous ne pouvez pas archiver", Line(closed, "X-ARCH").Message);
        Assert.Equal(StatutLigneImport.Valide, Line(closed, "X-AUTH").StatutLigne);
        Assert.EndsWith(ImportRules.AuthorIgnored, Line(closed, "X-AUTH").Message);

        // An editor archives in their own direction only; human resources never.
        Assert.Equal(StatutLigneImport.Valide, Line(await AnalyseAsync(host, editorAud, csv), "X-ARCH").StatutLigne);
        var otherDirection = Line(await AnalyseAsync(host, editorJur, csv), "X-ARCH");
        Assert.Equal(StatutLigneImport.Erreur, otherDirection.StatutLigne);
        Assert.Contains("que les documents de votre direction", otherDirection.Message);
        Assert.Contains("vous ne pouvez pas archiver", Line(await AnalyseAsync(host, humanResources, csv), "X-ARCH").Message);

        // The author column: ignored with a warning for an editor (even an unknown name), applied and checked for an administrator.
        var asEditor = await AnalyseAsync(host, editorAud, csv);
        Assert.Equal(StatutLigneImport.Valide, Line(asEditor, "X-NOBODY").StatutLigne);
        Assert.EndsWith(ImportRules.AuthorIgnored, Line(asEditor, "X-AUTH").Message);
        Assert.DoesNotContain(ImportRules.AuthorIgnored, Line(asEditor, "X-PLAIN").Message);
        var asAdmin = await AnalyseAsync(host, admin, csv);
        Assert.Equal(StatutLigneImport.Valide, Line(asAdmin, "X-ARCH").StatutLigne);
        Assert.Equal(StatutLigneImport.Valide, Line(asAdmin, "X-AUTH").StatutLigne);
        Assert.DoesNotContain(ImportRules.AuthorIgnored, Line(asAdmin, "X-AUTH").Message);
        Assert.Equal(StatutLigneImport.Erreur, Line(asAdmin, "X-NOBODY").StatutLigne);
        Assert.Contains("Auteur introuvable", Line(asAdmin, "X-NOBODY").Message);

        // What is written: the editor is the author of what they import, the named author only through an administrator.
        await ImportAsync(host, editorAud, "E-AUTH;t;Autre;AUD;01/01/2020;En ligne;" + matricule + ";e.pdf;\r\n" + csv.Split("\r\n")[0] + "\r\n");
        await ImportAsync(host, admin, csv.Split("\r\n")[1] + "\r\n");
        await using (var db = host.NewContext())
        {
            var documents = await db.Documents.AsNoTracking().ToDictionaryAsync(d => d.Reference);
            Assert.Equal(editorAud.EmployeId, documents["E-AUTH"].EmployeId);
            Assert.Equal(StatutDocument.Archive, documents["X-ARCH"].Statut);
            Assert.Equal(editorAud.EmployeId, documents["X-ARCH"].EmployeId);
            Assert.Equal(named.EmployeId, documents["X-AUTH"].EmployeId);
        }
    }

    [Fact]
    public async Task A_folder_named_archives_needs_the_same_right_as_the_status_column()
    {
        var root = NewRoot();
        Pdf(root, Path.Combine("Archives", "2018", "NSE-0001 note.pdf"));
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;
        var editorJur = await SubjectAsync(host, RoleNames.Editeur, "JUR");
        var editorAud = await SubjectAsync(host, RoleNames.Editeur, "AUD");

        async Task<LigneImportViewModel> BrowseAs(AccessSubject subject)
        {
            using var scope = host.Services.CreateScope();
            var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
            import.ActAs(subject);
            var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            return (await import.AnalyserDossierAsync(null, type.Id, recursif: true, "AUD", "Autre")).Lignes.Single();
        }

        var refused = await BrowseAs(editorJur);
        Assert.Equal(StatutLigneImport.Erreur, refused.StatutLigne);
        Assert.Contains("que les documents de votre direction", refused.Message);
        Assert.Equal(StatutLigneImport.Valide, (await BrowseAs(editorAud)).StatutLigne);
    }

    [Fact]
    public async Task A_file_whose_content_or_office_container_is_wrong_is_refused_at_the_analysis()
    {
        var root = NewRoot();
        Pdf(root, "ok.pdf");
        File.WriteAllBytes(Path.Combine(root, "fake.docx"), "PK\u0003\u0004 just the signature"u8.ToArray());
        File.WriteAllBytes(Path.Combine(root, "exe.pdf"), "MZ\u0090\u0000 an executable"u8.ToArray());
        var macros = new byte[512 + 128];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(macros, 0);
        Encoding.Unicode.GetBytes("Macros").CopyTo(macros, 512);
        macros[512 + 64] = 14;
        macros[512 + 66] = 1;
        File.WriteAllBytes(Path.Combine(root, "macros.doc"), macros);
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;
        var admin = await SubjectAsync(host, RoleNames.AdministrateurIT, "AUD");

        var analysis = await AnalyseAsync(host, admin,
            "C-OK;t;Autre;AUD;01/01/2020;;;ok.pdf;\r\n" +
            "C-DOCX;t;Autre;AUD;01/01/2020;;;fake.docx;\r\n" +
            "C-EXE;t;Autre;AUD;01/01/2020;;;exe.pdf;\r\n" +
            "C-MACRO;t;Autre;AUD;01/01/2020;;;macros.doc;\r\n");

        Assert.Equal(StatutLigneImport.Valide, Line(analysis, "C-OK").StatutLigne);
        Assert.Equal("Fichier refusé : " + OfficeContainerCheck.MalformedRefusal, Line(analysis, "C-DOCX").Message);
        Assert.Equal("Fichier refusé : Le contenu du fichier ne correspond pas à son type.", Line(analysis, "C-EXE").Message);
        Assert.Equal("Fichier refusé : " + OfficeContainerCheck.MacrosRefusal, Line(analysis, "C-MACRO").Message);
        Assert.Equal(1, analysis.NombreValides);
    }

    private sealed class FakeScanner(ScanVerdict verdict, Func<int> storedFiles) : IAntivirusScanner
    {
        public bool IsEnabled => true;
        public readonly List<int> StoredFilesAtScan = [];
        public Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default)
        {
            StoredFilesAtScan.Add(storedFiles());
            return Task.FromResult(verdict);
        }
    }

    // The files of the documents space (an import with no archived status lands there).
    private static int StoredDocumentFiles(string storageRoot)
    {
        string documents = Path.Combine(storageRoot, EspaceStockage.Documents);
        return Directory.Exists(documents) ? Directory.EnumerateFiles(documents, "*", SearchOption.AllDirectories).Count() : 0;
    }

    [Theory]
    [InlineData(ScanVerdict.Threat, "Le fichier a été refusé par l'analyse antivirus.")]
    [InlineData(ScanVerdict.Unavailable, "L'analyse antivirus est momentanément indisponible")]
    [InlineData(ScanVerdict.Clean, null)]
    public async Task The_antivirus_reads_the_stored_copy_and_a_refused_file_leaves_nothing_behind(ScanVerdict verdict, string? reason)
    {
        var root = NewRoot();
        Pdf(root, "v.pdf");
        string? storage = null;
        var scanner = new FakeScanner(verdict, () => StoredDocumentFiles(storage!));
        await using var host = await HostAsync(root, scanner);
        storage = host.Root;
        _ = host.Factory.Server;
        var admin = await SubjectAsync(host, RoleNames.AdministrateurIT, "AUD");

        var result = await ImportAsync(host, admin, "V-1;t;Autre;AUD;01/01/2020;;;v.pdf;\r\n");

        Assert.Equal([1], scanner.StoredFilesAtScan); // scanned once, while the copy was on the share (the copy is what is checked)
        await using var db = host.NewContext();
        if (reason is null)
        {
            Assert.Equal(1, result.NombreImportes);
            Assert.True(await db.Documents.AnyAsync(d => d.Reference == "V-1"));
            return;
        }

        Assert.Equal(0, result.NombreImportes);
        Assert.Equal(1, result.NombreEchecs);
        Assert.StartsWith("V-1 : " + reason, result.Messages.Single());
        Assert.False(await db.Documents.AnyAsync(d => d.Reference == "V-1"));
        Assert.Equal(0, StoredDocumentFiles(host.Root));                                     // the copy was removed
        Assert.True(await db.AnomaliesLog.AnyAsync(a => a.TypeAnomalie == TypeAnomalie.FichierInterdit));
        Assert.Equal(verdict == ScanVerdict.Threat, await db.CourrielsSortants.AnyAsync(c => c.Destinataire == "securite@africagoldenbank.com"));
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        process.WaitForExit(10_000);
        Assert.True(Directory.Exists(link) && SafePaths.IsReparsePoint(link), "the junction could not be created");
    }

    [Fact]
    public async Task No_junction_below_the_import_root_is_followed_by_a_file_path_or_a_sub_folder()
    {
        var root = NewRoot();
        var outside = NewRoot();
        Pdf(outside, "secret.pdf");
        Pdf(root, Path.Combine("notes-de-service", "sub", "own.pdf"));
        string link = Path.Combine(root, "notes-de-service", "sub", "link");
        Junction(link, outside);
        try
        {
            await using var host = await HostAsync(root);
            _ = host.Factory.Server;
            var editor = await SubjectAsync(host, RoleNames.Editeur, "AUD");

            using var scope = host.Services.CreateScope();
            var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
            import.ActAs(editor);
            import.ConfineTo("notes-de-service");
            var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");

            // A path through a junction in an intermediate folder: not found (as if it did not exist).
            var analysis = await import.AnalyserAsync(await SourceAsync(import,
                "J-OUT;t;Autre;AUD;01/01/2020;;;sub/link/secret.pdf;\r\nJ-OWN;t;Autre;AUD;01/01/2020;;;sub/own.pdf;\r\n"), type.Id);
            Assert.Equal("Fichier physique introuvable.", Line(analysis, "J-OUT").Message);
            Assert.Equal(StatutLigneImport.Valide, Line(analysis, "J-OWN").StatutLigne);

            // A sub-folder through the junction is refused before any browsing; its parent is browsed without entering it.
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => import.AnalyserDossierAsync("sub/link", type.Id, true, "AUD", "Autre"));
            Assert.Contains("lien ou une jonction", refused.Message);
            var browsed = await import.AnalyserDossierAsync("sub", type.Id, true, "AUD", "Autre");
            Assert.Equal(["sub/own.pdf"], browsed.Lignes.Select(l => l.CheminFichier));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    [Fact]
    public async Task A_space_folder_that_is_itself_a_junction_is_neither_browsed_nor_read()
    {
        var root = NewRoot();
        var outside = NewRoot();
        Pdf(outside, "secret.pdf");
        string space = Path.Combine(root, "notes-de-service");
        Junction(space, outside);
        try
        {
            await using var host = await HostAsync(root);
            _ = host.Factory.Server;
            var editor = await SubjectAsync(host, RoleNames.Editeur, "AUD");

            using var scope = host.Services.CreateScope();
            var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
            import.ActAs(editor);
            import.ConfineTo("notes-de-service");
            var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");

            // Browsing the space itself (no sub-folder): refused before anything is listed.
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => import.AnalyserDossierAsync(null, type.Id, true, "AUD", "Autre"));
            Assert.Contains("lien ou une jonction", refused.Message);

            var analysis = await import.AnalyserAsync(await SourceAsync(import, "S-OUT;t;Autre;AUD;01/01/2020;;;secret.pdf;\r\n"), type.Id);
            Assert.Equal("Fichier physique introuvable.", Line(analysis, "S-OUT").Message);
        }
        finally
        {
            if (Directory.Exists(space)) Directory.Delete(space);
        }
    }

    [Fact]
    public async Task The_page_imports_as_the_signed_in_person()
    {
        var root = NewRoot();
        Pdf(root, Path.Combine("notes-de-service", "archives", "NSE-0042 vieille note.pdf"));
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;

        async Task ImportFolderAsync(string role, string direction)
        {
            var email = $"page-{Guid.NewGuid():N}@africagoldenbank.com";
            await GedFixture.CreateUserAsync(host.Services, email, role, direction);
            var client = host.Factory.CreateAppClient();
            Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
            var page = await (await client.GetAsync("/espace/notes-de-service/Importer")).Content.ReadAsStringAsync();
            var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var response = await client.PostAsync("/espace/notes-de-service/ConfirmerImportDossier", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["sousDossier"] = "", ["recursif"] = "true",
                ["directionParDefaut"] = "AUD", ["categorieParDefaut"] = "Autre"
            }));
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Redirect, $"import answered {(int)response.StatusCode}");
        }

        // An editor of another direction cannot create the archived document; an editor of its direction can.
        await ImportFolderAsync(RoleNames.Editeur, "JUR");
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Documents WHERE EstImporte = 1"));
        await ImportFolderAsync(RoleNames.Editeur, "AUD");
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM Documents WHERE EstImporte = 1 AND Statut = {(int)StatutDocument.Archive}"));
    }
}
