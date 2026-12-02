using ged_banque.Cli;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1: the tool that fills the hashes of existing rows, run as a separate process like on the production copy.</summary>
public sealed class FillHashesCommandTests
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    [Fact]
    public async Task Existing_rows_get_their_hash_and_size_missing_files_are_listed_and_a_dry_run_changes_nothing()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var environment = new Dictionary<string, string> { ["StockageFichiers__CheminRacine"] = host.Root };
        var content = "%PDF-1.4 legacy file"u8.ToArray();
        Directory.CreateDirectory(Path.Combine(host.Root, "document", "legacy"));
        await File.WriteAllBytesAsync(Path.Combine(host.Root, "document", "legacy", "a.pdf"), content);

        Guid present, absent;
        await using (var db = host.NewContext())
        {
            var direction = await db.Directions.FirstAsync();
            var categorie = await db.Categories.FirstAsync();
            var type = await db.TypesDocument.FirstAsync();
            var user = await GedFixture.CreateUserAsync(host.Services, $"leg-{Guid.NewGuid():N}@africagoldenbank.com", Models.Enums.RoleNames.AdministrateurIT);
            var author = (await db.Employes.FirstAsync(e => e.UtilisateurId == user)).Id;
            var document = new Document { Reference = "LEG-1", Titre = "legacy", DirectionId = direction.Id, CategorieId = categorie.Id, TypeDocumentId = type.Id, EmployeId = author, DatePublication = DateTime.Now, EstActif = true };
            db.Documents.Add(document);
            var v1 = new VersionDocument { DocumentId = document.Id, NumeroVersion = 1, CheminFichier = "document/legacy/a.pdf", EstActive = false, DateDebutValidite = DateTime.Now };
            var v2 = new VersionDocument { DocumentId = document.Id, NumeroVersion = 2, CheminFichier = "document/legacy/gone.pdf", EstActive = true, DateDebutValidite = DateTime.Now };
            db.Versions.AddRange(v1, v2);
            await db.SaveChangesAsync();
            present = v1.Id; absent = v2.Id;
        }

        var dry = await AdminProcess.RunAsync(host, [FillHashesCommand.Name, FillHashesCommand.DryRunFlag], environment);
        Assert.True(dry.ExitCode == 0, dry.Error + dry.Output);
        Assert.Contains("simulation", dry.Output);
        await using (var db = host.NewContext())
            Assert.Null((await db.Versions.AsNoTracking().SingleAsync(v => v.Id == present)).Sha256);

        var real = await AdminProcess.RunAsync(host, [FillHashesCommand.Name], environment);
        Assert.True(real.ExitCode == 0, real.Error + real.Output);
        Assert.Contains("gone.pdf", real.Output); // the missing file is listed, not an error

        await using (var db = host.NewContext())
        {
            var filled = await db.Versions.AsNoTracking().SingleAsync(v => v.Id == present);
            Assert.Equal(Hash(content), filled.Sha256);
            Assert.Equal(content.Length, filled.SizeBytes);
            Assert.Null((await db.Versions.AsNoTracking().SingleAsync(v => v.Id == absent)).Sha256); // untouched
        }

        // Re-running only meets the row that still has no file.
        var again = await AdminProcess.RunAsync(host, [FillHashesCommand.Name], environment);
        Assert.Contains("0 ligne(s) renseignée(s)", again.Output);
    }
}
