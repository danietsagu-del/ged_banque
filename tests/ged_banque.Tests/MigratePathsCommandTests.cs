using ged_banque.Cli;
using ged_banque.Models;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.6 (data step): rows pointing outside the spaces are copied in, verified, repointed; originals are never touched.</summary>
public sealed class MigratePathsCommandTests
{
    [Fact]
    public async Task A_legacy_absolute_path_is_copied_into_its_space_verified_and_repointed_and_the_original_stays()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var environment = new Dictionary<string, string> { ["StockageFichiers__CheminRacine"] = host.Root };
        var legacyFolder = Path.Combine(Path.GetTempPath(), "ged_legacy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(legacyFolder);
        var legacy = Path.Combine(legacyFolder, "old.pdf");
        var content = "%PDF-1.4 legacy absolute"u8.ToArray();
        await File.WriteAllBytesAsync(legacy, content);

        Guid good, missing, inside;
        await using (var db = host.NewContext())
        {
            var user = await GedFixture.CreateUserAsync(host.Services, $"mig-{Guid.NewGuid():N}@africagoldenbank.com", Models.Enums.RoleNames.AdministrateurIT);
            var document = new Document
            {
                Reference = "MIG-1", Titre = "t", DirectionId = (await db.Directions.FirstAsync()).Id, CategorieId = (await db.Categories.FirstAsync()).Id,
                TypeDocumentId = (await db.TypesDocument.FirstAsync()).Id, EmployeId = (await db.Employes.FirstAsync(e => e.UtilisateurId == user)).Id,
                DatePublication = DateTime.Now, EstActif = true
            };
            db.Documents.Add(document);
            var v1 = new VersionDocument { DocumentId = document.Id, NumeroVersion = 1, CheminFichier = legacy, EstActive = false, DateDebutValidite = DateTime.Now };
            var v2 = new VersionDocument { DocumentId = document.Id, NumeroVersion = 2, CheminFichier = Path.Combine(legacyFolder, "gone.pdf"), EstActive = false, DateDebutValidite = DateTime.Now };
            var v3 = new VersionDocument { DocumentId = document.Id, NumeroVersion = 3, CheminFichier = $"document/{document.Id}/already.pdf", EstActive = true, DateDebutValidite = DateTime.Now };
            db.Versions.AddRange(v1, v2, v3);
            await db.SaveChangesAsync();
            good = v1.Id; missing = v2.Id; inside = v3.Id;
        }

        var dry = await AdminProcess.RunAsync(host, [MigratePathsCommand.Name, MigratePathsCommand.DryRunFlag], environment);
        Assert.True(dry.ExitCode == 0, dry.Error + dry.Output);
        await using (var db = host.NewContext())
            Assert.Equal(legacy, (await db.Versions.AsNoTracking().SingleAsync(v => v.Id == good)).CheminFichier); // nothing changed

        var real = await AdminProcess.RunAsync(host, [MigratePathsCommand.Name], environment);
        Assert.True(real.ExitCode == 0, real.Error + real.Output);
        Assert.Contains("gone.pdf", real.Output);

        await using var check = host.NewContext();
        var migrated = await check.Versions.AsNoTracking().SingleAsync(v => v.Id == good);
        Assert.StartsWith("document/", migrated.CheminFichier);
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(host.Root, migrated.CheminFichier.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Equal(64, migrated.Sha256!.Length);
        Assert.True(File.Exists(legacy));                                                                        // the original stays
        Assert.Equal(Path.Combine(legacyFolder, "gone.pdf"), (await check.Versions.AsNoTracking().SingleAsync(v => v.Id == missing)).CheminFichier); // absent: untouched
        Assert.EndsWith("already.pdf", (await check.Versions.AsNoTracking().SingleAsync(v => v.Id == inside)).CheminFichier);               // already fine: untouched

        var again = await AdminProcess.RunAsync(host, [MigratePathsCommand.Name], environment);
        Assert.Contains("0 fichier(s) copié(s)", again.Output);
        Directory.Delete(legacyFolder, recursive: true);
    }
}
