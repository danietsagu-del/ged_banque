using System.Diagnostics;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.5: 500 lines in a pass take well under 2 minutes, and a re-run carries on with the rest.</summary>
public sealed class ImportLoadTests
{
    [Fact]
    public async Task Five_hundred_files_import_in_under_two_minutes_and_the_rest_follows_on_the_next_pass()
    {
        var root = Path.Combine(Path.GetTempPath(), "ged_load_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        for (var i = 1; i <= 520; i++) await File.WriteAllTextAsync(Path.Combine(root, $"NSE-{i:D4}.pdf"), $"%PDF-1.4 file {i}");

        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = root });
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var userId = await GedFixture.CreateUserAsync(host.Services, $"load-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        var author = await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync();

        var clock = Stopwatch.StartNew();
        var first = await import.ImporterDossierAsync(null, type.Id, author, true, "AUD", "Autre");
        clock.Stop();

        Assert.Equal(500, first.NombreImportes);
        Assert.Equal(0, first.NombreEchecs);
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(2), $"500 lines took {clock.Elapsed}");

        using var secondScope = host.Services.CreateScope();
        var second = await secondScope.ServiceProvider.GetRequiredService<IImportDocumentsService>().ImporterDossierAsync(null, type.Id, author, true, "AUD", "Autre");
        Assert.Equal(20, second.NombreImportes); // the re-run carries on where the first stopped
        Assert.Equal(520, await db.Documents.AsNoTracking().CountAsync(d => d.EstImporte));
    }
}
