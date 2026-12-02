using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// One import root serves every type of document. Human resources import from the folder of their own space only (named like its slug);
/// administrators keep the whole root. The same holds for the folder browser and for the paths named by an uploaded CSV file.
/// </summary>
public sealed class ImportFolderConfinementTests
{
    private static readonly byte[] Pdf = "%PDF-1.4 test"u8.ToArray();

    /// <summary>A root with the files of three places: the space "notes-de-service", another department's folder and the root itself.</summary>
    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "ged_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "notes-de-service"));
        Directory.CreateDirectory(Path.Combine(root, "credit"));
        File.WriteAllBytes(Path.Combine(root, "notes-de-service", "note-rh.pdf"), Pdf);
        File.WriteAllBytes(Path.Combine(root, "credit", "dossier-credit.pdf"), Pdf);
        File.WriteAllBytes(Path.Combine(root, "racine.pdf"), Pdf);
        return root;
    }

    private static Task<IsolatedHost> HostAsync(string root) =>
        IsolatedHost.CreateAsync(new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = root });

    [Fact]
    public async Task Narrowed_to_a_space_the_browser_sees_only_its_folder_and_cannot_leave_it()
    {
        var root = NewRoot();
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");

        // Whole root (administrator): the three files.
        Assert.Equal(3, (await import.AnalyserDossierAsync(null, type.Id, recursif: true, "AUD", "Autre")).NombreFichiersParcourus);

        import.ConfineTo("notes-de-service");
        Assert.EndsWith("notes-de-service", import.CheminRacineFichiersHistoriques);
        Assert.Equal(1, (await import.AnalyserDossierAsync(null, type.Id, recursif: true, "AUD", "Autre")).NombreFichiersParcourus);

        // Leaving the folder, by any path, is refused.
        foreach (var attempt in new[] { "..", "../credit", @"..\credit", "../../", "sub/../../credit" })
            await Assert.ThrowsAnyAsync<Exception>(() => import.AnalyserDossierAsync(attempt, type.Id, recursif: true, "AUD", "Autre"));

        // Widening again (administrator) gives the whole root back.
        import.ConfineTo(null);
        Assert.Equal(3, (await import.AnalyserDossierAsync(null, type.Id, recursif: true, "AUD", "Autre")).NombreFichiersParcourus);
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("c:")]
    public async Task Only_a_simple_folder_name_can_narrow_the_root(string name)
    {
        await using var host = await HostAsync(NewRoot());
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();

        Assert.Throws<ArgumentException>(() => scope.ServiceProvider.GetRequiredService<IImportDocumentsService>().ConfineTo(name));
    }

    [Fact]
    public async Task The_paths_named_by_an_uploaded_file_are_resolved_inside_the_folder_of_the_space_only()
    {
        var root = NewRoot();
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        import.ConfineTo("notes-de-service");

        var csv = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                  "H-OWN;t;Autre;AUD;01/01/2020;En ligne;;note-rh.pdf;TOUS\r\n" +
                  "H-OTHER;t;Autre;AUD;01/01/2020;En ligne;;credit/dossier-credit.pdf;TOUS\r\n" +
                  "H-UP;t;Autre;AUD;01/01/2020;En ligne;;../credit/dossier-credit.pdf;TOUS\r\n" +
                  "H-ROOT;t;Autre;AUD;01/01/2020;En ligne;;racine.pdf;TOUS\r\n";
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var source = await import.EnregistrerSourceAsync(new FormFile(stream, 0, stream.Length, "f", "import.csv"));

        var analysis = await import.AnalyserAsync(source, type.Id);

        Assert.Equal(StatutLigneImport.Valide, analysis.Lignes.Single(l => l.Reference == "H-OWN").StatutLigne);
        foreach (var reference in new[] { "H-OTHER", "H-UP", "H-ROOT" })
            Assert.Equal(StatutLigneImport.Erreur, analysis.Lignes.Single(l => l.Reference == reference).StatutLigne); // not found in the folder of the space
    }

    [Fact]
    public async Task Human_resources_import_only_their_folder_through_the_page_and_an_administrator_the_rest()
    {
        var root = NewRoot();
        await using var host = await HostAsync(root);
        _ = host.Factory.Server;
        var hrEmail = $"rh-{Guid.NewGuid():N}@africagoldenbank.com";
        var adminEmail = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, hrEmail, RoleNames.HumanResources, "DCH");
        await GedFixture.CreateUserAsync(host.Services, adminEmail, RoleNames.AdministrateurIT, "AUD");

        async Task ImportFromTheRootAsync(string email)
        {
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

        // Human resources start from the root of the page: they get their own folder, nothing else.
        await ImportFromTheRootAsync(hrEmail);
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Documents WHERE EstImporte = 1"));
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Documents WHERE EstImporte = 1 AND Reference LIKE N'%note-rh%'"));

        // An administrator imports the rest of the root (the other folder and the root itself).
        await ImportFromTheRootAsync(adminEmail);
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Documents WHERE EstImporte = 1"));
    }
}
