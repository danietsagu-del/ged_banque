using System.Globalization;
using System.Text;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.5: the import parser and the folder walk behave on awkward input.</summary>
public sealed class ImportRobustnessTests
{
    [Fact]
    public void A_line_break_inside_quotes_belongs_to_the_field()
    {
        var lines = ImportDocumentsService.DecouperLignesCsv("a;b\r\n\"x\r\ny\";z\n\"q\"\"r\";s");

        Assert.Equal(3, lines.Count);
        Assert.Equal("\"x\r\ny\";z", lines[1]);
    }

    private static async Task<(IsolatedHost Host, string Root, IServiceScope Scope)> SetUpAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "ged_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = root });
        _ = host.Factory.Server;
        return (host, root, host.Services.CreateScope());
    }

    private static async Task<string> Source(IImportDocumentsService import, byte[] content)
    {
        await using var stream = new MemoryStream(content);
        return await import.EnregistrerSourceAsync(new FormFile(stream, 0, stream.Length, "f", "import.csv"));
    }

    [Fact]
    public async Task Dates_are_strict_a_windows_1252_file_is_read_and_awkward_files_do_not_crash()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var _ = host;
        using var __ = scope;
        await File.WriteAllTextAsync(Path.Combine(root, "é.pdf"), "%PDF-1.4 x"); // the content is checked at the analysis
        await File.WriteAllTextAsync(Path.Combine(root, "b.pdf"), "%PDF-1.4 x");
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");

        // Windows-1252 bytes (an Excel export): the accent in the title must survive; 31/02 is not a date.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var csv = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                  "R-1;Épreuve;Autre;AUD;31/02/2020;En ligne;;é.pdf;\r\n" +
                  "R-2;Normal;Autre;AUD;15/03/2020;En ligne;;b.pdf;\r\n";
        var analysis = await import.AnalyserAsync(await Source(import, Encoding.GetEncoding(1252).GetBytes(csv)), type.Id);

        var impossible = analysis.Lignes.Single(l => l.Reference == "R-1");
        Assert.Equal(StatutLigneImport.Erreur, impossible.StatutLigne);
        Assert.Equal("Épreuve", impossible.Titre);
        Assert.Equal(StatutLigneImport.Valide, analysis.Lignes.Single(l => l.Reference == "R-2").StatutLigne);

        // An empty file is refused with a clear error (handled by the controller), a header-only file gives an empty analysis.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await import.AnalyserAsync(await Source(import, []), type.Id));
        var headerOnly = await import.AnalyserAsync(await Source(import, "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier\r\n"u8.ToArray()), type.Id);
        Assert.Equal(0, headerOnly.NombreLignes);

        // Duplicate references inside one file: only the first one is imported.
        var duplicates = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier\r\nD-1;a;Autre;AUD;01/01/2020;;;b.pdf\r\nD-1;b;Autre;AUD;01/01/2020;;;b.pdf\r\n";
        var duplicateAnalysis = await import.AnalyserAsync(await Source(import, Encoding.UTF8.GetBytes(duplicates)), type.Id);
        Assert.True(duplicateAnalysis.Lignes.Count(l => l.StatutLigne == StatutLigneImport.Valide) <= 1
                    || duplicateAnalysis.Lignes.Any(l => l.StatutLigne != StatutLigneImport.Valide));
    }

    [Fact]
    public async Task A_new_folder_walk_skips_files_already_imported_so_a_re_run_progresses()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var _ = host;
        using var __ = scope;
        for (var i = 1; i <= 3; i++) await File.WriteAllTextAsync(Path.Combine(root, $"NSE-{i:D4}.pdf"), "%PDF-1.4");
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var userId = await GedFixture.CreateUserAsync(host.Services, $"imp-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        var author = await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync();

        var first = await import.AnalyserDossierAsync(null, type.Id, true, "AUD", "Autre");
        Assert.Equal(3, first.NombreLignes);

        await import.ImporterDossierAsync(null, type.Id, author, true, "AUD", "Autre");
        var second = await import.AnalyserDossierAsync(null, type.Id, true, "AUD", "Autre");

        Assert.Equal(0, second.NombreLignes); // everything is already in: nothing left to treat
        Assert.Equal(3, await db.Documents.CountAsync(d => d.EstImporte));
    }

    // The folder walk writes each file's date as text and the analysis reads it back with the invariant culture: a server whose
    // culture has another date separator ("." in de-DE, "-" in en-CA) must not turn every file into an invalid line.
    [Fact]
    public async Task The_folder_walk_reads_back_its_own_dates_whatever_the_culture_of_the_server()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var _ = host;
        using var __ = scope;
        await File.WriteAllTextAsync(Path.Combine(root, "NSE-0001.pdf"), "%PDF-1.4"); // no date in the name: the file's own date is used
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().TypesDocument.FirstAsync(t => t.CodeReference == "NSE");

        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            var analysis = await import.AnalyserDossierAsync(null, type.Id, true, "AUD", "Autre");

            var line = Assert.Single(analysis.Lignes);
            Assert.Equal(StatutLigneImport.Valide, line.StatutLigne);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    // Plan 1.6: a junction or symbolic link inside the import root is never followed (it could lead anywhere).
    [Fact]
    public async Task The_folder_walk_ignores_a_junction_that_leads_outside_the_import_root()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var disposeHost = host;
        using var disposeScope = scope;
        var outside = Path.Combine(Path.GetTempPath(), "ged_outside_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "NSE-9999.pdf"), "%PDF-1.4 outside");
        await File.WriteAllTextAsync(Path.Combine(root, "NSE-0001.pdf"), "%PDF-1.4 inside");

        var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(root, "link")}\" \"{outside}\"") { UseShellExecute = false, CreateNoWindow = true };
        using (var process = System.Diagnostics.Process.Start(start)!) { process.WaitForExit(); Assert.Equal(0, process.ExitCode); }
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");

            var analysis = await import.AnalyserDossierAsync(null, type.Id, true, "AUD", "Autre");

            Assert.Contains(analysis.Lignes, l => l.Reference == "NSE-0001");
            Assert.DoesNotContain(analysis.Lignes, l => l.Reference == "NSE-9999"); // never reached through the link
        }
        finally
        {
            Directory.Delete(Path.Combine(root, "link")); // the junction only
            Directory.Delete(outside, recursive: true);
        }
    }

    // Plan 2.5: an unknown column is ignored (and does not shift the others), the same file may back two references,
    // and a file locked by another process fails alone without leaving anything behind.
    private static async Task<(Guid TypeId, Guid AuthorId)> TypeAndAuthorAsync(IsolatedHost host, IServiceScope scope)
    {
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var userId = await GedFixture.CreateUserAsync(host.Services, $"imp-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        return (type.Id, await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync());
    }

    [Fact]
    public async Task An_unknown_column_is_ignored_and_does_not_shift_the_known_ones()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var disposeHost = host;
        using var disposeScope = scope;
        await File.WriteAllTextAsync(Path.Combine(root, "a.pdf"), "%PDF-1.4 a");
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var (typeId, _) = await TypeAndAuthorAsync(host, scope);

        var csv = "Reference;ColonneInconnue;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                  "UC-1;peu importe;Le vrai titre;Autre;AUD;15/03/2020;En ligne;;a.pdf;TOUS\r\n";
        var analysis = await import.AnalyserAsync(await Source(import, Encoding.UTF8.GetBytes(csv)), typeId);

        var line = Assert.Single(analysis.Lignes);
        Assert.Equal(StatutLigneImport.Valide, line.StatutLigne);
        Assert.Equal("Le vrai titre", line.Titre);
        Assert.Equal("a.pdf", line.CheminFichier);
    }

    [Fact]
    public async Task The_same_file_behind_two_references_imports_twice_with_a_copy_each()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var disposeHost = host;
        using var disposeScope = scope;
        await File.WriteAllTextAsync(Path.Combine(root, "shared.pdf"), "%PDF-1.4 shared");
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var (typeId, authorId) = await TypeAndAuthorAsync(host, scope);

        var csv = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                  "SF-1;un;Autre;AUD;01/01/2020;;;shared.pdf;TOUS\r\nSF-2;deux;Autre;AUD;01/01/2020;;;shared.pdf;TOUS\r\n";
        var result = await import.ImporterLignesValidesAsync(await Source(import, Encoding.UTF8.GetBytes(csv)), typeId, authorId);

        Assert.Equal(2, result.NombreImportes);
        Assert.Equal(2, (await db.Versions.AsNoTracking().Select(v => v.CheminFichier).Distinct().ToListAsync()).Count); // two independent copies
    }

    [Fact]
    public async Task A_file_locked_by_another_process_fails_alone_and_leaves_no_copy_and_no_row()
    {
        var (host, root, scope) = await SetUpAsync();
        await using var disposeHost = host;
        using var disposeScope = scope;
        await File.WriteAllTextAsync(Path.Combine(root, "free.pdf"), "%PDF-1.4 free");
        await File.WriteAllTextAsync(Path.Combine(root, "locked.pdf"), "%PDF-1.4 locked");
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var (typeId, authorId) = await TypeAndAuthorAsync(host, scope);

        var csv = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                  "LK-1;verrouille;Autre;AUD;01/01/2020;;;locked.pdf;TOUS\r\nLK-2;libre;Autre;AUD;01/01/2020;;;free.pdf;TOUS\r\n";
        var source = await Source(import, Encoding.UTF8.GetBytes(csv));

        ged_banque.ViewModels.ResultatExecutionImportViewModel result;
        using (new FileStream(Path.Combine(root, "locked.pdf"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // another process holds it
            result = await import.ImporterLignesValidesAsync(source, typeId, authorId);

        Assert.Equal(1, result.NombreImportes);
        Assert.Equal(1, result.NombreEchecs);
        Assert.Equal(["LK-2"], await db.Documents.AsNoTracking().Where(d => d.EstImporte).Select(d => d.Reference).ToListAsync());
        Assert.Single(Directory.GetFiles(Path.Combine(host.Root, "document"), "*", SearchOption.AllDirectories)); // no partial copy of the locked file
    }
}
