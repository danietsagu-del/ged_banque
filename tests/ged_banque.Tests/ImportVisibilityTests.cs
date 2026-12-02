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

/// <summary>Plan item 1.7 (Q2): the CSV column Visibilite; the document's own direction is always included.</summary>
public sealed class ImportVisibilityTests
{
    [Fact]
    public async Task Visibilite_decides_who_sees_an_imported_document_and_the_owner_direction_is_always_included()
    {
        var importRoot = Path.Combine(Path.GetTempPath(), "ged_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(importRoot);
        foreach (var name in new[] { "a", "b", "c", "d", "e" }) await File.WriteAllTextAsync(Path.Combine(importRoot, name + ".pdf"), "%PDF-1.4 x"); // the content is checked at the analysis

        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = importRoot });
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var author = (await GedFixture.CreateUserAsync(host.Services, $"imp-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.Editeur)) is { } id
            ? await db.Employes.Where(e => e.UtilisateurId == id).Select(e => e.Id).SingleAsync() : Guid.Empty;
        // H-ARCH is archived: an administrator imports it (an import without ActAs creates no archived document).
        var adminId = await GedFixture.CreateUserAsync(host.Services, $"imp-admin-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        import.ActAs((await scope.ServiceProvider.GetRequiredService<IAccessSubjectLoader>().LoadAsync(adminId))!);

        var csv = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                  "H-ALL;t;Autre;AUD;01/01/2020;En ligne;;a.pdf;TOUS\r\n" +
                  "H-JUR;t;Autre;AUD;01/01/2020;En ligne;;b.pdf;JUR\r\n" +
                  "H-EMPTY;t;Autre;AUD;01/01/2020;En ligne;;c.pdf;\r\n" +
                  "H-UNKNOWN;t;Autre;AUD;01/01/2020;En ligne;;d.pdf;JUR|NOPE\r\n" +
                  "H-ARCH;t;Autre;AUD;01/01/2020;Archivé;;e.pdf;CRED\r\n";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var source = await import.EnregistrerSourceAsync(new FormFile(stream, 0, stream.Length, "f", "import.csv"));

        var analysis = await import.AnalyserAsync(source, type.Id);
        var unknown = analysis.Lignes.Single(l => l.Reference == "H-UNKNOWN");
        Assert.Equal(StatutLigneImport.Erreur, unknown.StatutLigne);
        Assert.Contains("NOPE", unknown.Message);
        Assert.Equal(4, analysis.NombreValides);

        await import.ImporterLignesValidesAsync(source, type.Id, author);

        var documents = await db.Documents.AsNoTracking().Include(d => d.DirectionsAutorisees).Include(d => d.Direction)
            .Where(d => d.Reference.StartsWith("H-")).ToDictionaryAsync(d => d.Reference);
        Assert.DoesNotContain("H-UNKNOWN", documents.Keys);

        Assert.True(documents["H-ALL"].VisibleParTous);
        Assert.False(documents["H-JUR"].VisibleParTous);
        Assert.Equal(["AUD", "JUR"], documents["H-JUR"].DirectionsAutorisees.Select(d => d.Code).Order());   // AUD (owner) added
        Assert.Equal(["AUD"], documents["H-EMPTY"].DirectionsAutorisees.Select(d => d.Code));               // default: own direction only
        Assert.False(documents["H-EMPTY"].VisibleParTous);
        Assert.Equal(StatutDocument.Archive, documents["H-ARCH"].Statut);
        Assert.Equal(["AUD", "CRED"], documents["H-ARCH"].DirectionsAutorisees.Select(d => d.Code).Order());
    }

    [Fact]
    public void The_read_only_report_for_already_imported_documents_exists_and_never_modifies_data()
    {
        var script = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "scripts", "imported-documents-report.sql"));
        Assert.Contains("EstImporte", script);
        Assert.DoesNotContain("UPDATE ", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE ", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INSERT ", script, StringComparison.OrdinalIgnoreCase);
    }
}
