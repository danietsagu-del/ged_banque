using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1, "Ligne d'import": a line that fails to save leaves no copied file and no phantom row, and the next line still imports.</summary>
public sealed class ImportTransactionTests
{
    /// <summary>Refuses the first save that inserts a document, like a database error at the worst moment (after the copy).</summary>
    private sealed class FailFirstDocumentSave : SaveChangesInterceptor
    {
        private int _failures;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var inserts = eventData.Context!.ChangeTracker.Entries<ged_banque.Models.Document>().Any(e => e.State == EntityState.Added);
            if (inserts && Interlocked.Exchange(ref _failures, 1) == 0) throw new DbUpdateException("simulated failure of the first document insert");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task A_failed_line_removes_its_copy_and_leaves_no_tracked_row_so_the_other_line_imports()
    {
        var source = Path.Combine(Path.GetTempPath(), "ged_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "NSE-0001.pdf"), "%PDF-1.4 first");
        await File.WriteAllTextAsync(Path.Combine(source, "NSE-0002.pdf"), "%PDF-1.4 second");

        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = source },
            services => services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(new FailFirstDocumentSave())));
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var userId = await GedFixture.CreateUserAsync(host.Services, $"imp-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        var author = await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync();

        var result = await import.ImporterDossierAsync(null, type.Id, author, true, "AUD", "Autre");

        Assert.True(result.NombreImportes == 1, string.Join(" / ", result.Messages) + $" imported={result.NombreImportes} failed={result.NombreEchecs}");
        Assert.Equal(1, result.NombreEchecs);
        Assert.Equal(1, await db.Documents.AsNoTracking().CountAsync(d => d.EstImporte));

        // Exactly one file on the share: the failed line's copy was removed (not left as an orphan).
        var onShare = Directory.GetFiles(Path.Combine(host.Root, "document"), "*", SearchOption.AllDirectories);
        Assert.Single(onShare);

        // The surviving version carries the hash and size of its source file.
        var version = await db.Versions.AsNoTracking().SingleAsync();
        Assert.Equal(64, version.Sha256!.Length);
        Assert.Equal(new FileInfo(onShare[0]).Length, version.SizeBytes);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(onShare[0]))), version.Sha256);
    }

    /// <summary>Another import saves the same reference between the check and the write: inserted from a SEPARATE connection, just before the save.</summary>
    private sealed class ConcurrentSameReference(Func<string, Task> insertElsewhere) : SaveChangesInterceptor
    {
        private int _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var adding = eventData.Context!.ChangeTracker.Entries<ged_banque.Models.Document>().FirstOrDefault(e => e.State == EntityState.Added);
            if (adding is not null && adding.Entity.Reference == "NSE-0001" && Interlocked.Exchange(ref _done, 1) == 0)
                await insertElsewhere(adding.Entity.Reference);
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task A_reference_saved_by_someone_else_meanwhile_is_reported_as_already_imported_not_as_a_failure()
    {
        var source = Path.Combine(Path.GetTempPath(), "ged_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "NSE-0001.pdf"), "%PDF-1.4 first");
        await File.WriteAllTextAsync(Path.Combine(source, "NSE-0002.pdf"), "%PDF-1.4 second");

        IsolatedHost? host = null;
        var interceptor = new ConcurrentSameReference(async reference =>
        {
            await using var other = host!.NewContext();
            var template = await other.Documents.AsNoTracking().FirstOrDefaultAsync();
            other.Documents.Add(new ged_banque.Models.Document
            {
                Reference = reference, Titre = "saved by a concurrent import", DatePublication = DateTime.Now, EstActif = true, EstImporte = true,
                DirectionId = (await other.Directions.FirstAsync()).Id, CategorieId = (await other.Categories.FirstAsync(c => c.TypeDocument.CodeReference == "NSE")).Id,
                TypeDocumentId = (await other.TypesDocument.FirstAsync(t => t.CodeReference == "NSE")).Id, EmployeId = (await other.Employes.FirstAsync()).Id
            });
            await other.SaveChangesAsync();
        });
        host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = source },
            services => services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(interceptor)));
        await using var disposeHost = host;
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
        var userId = await GedFixture.CreateUserAsync(host.Services, $"imp-{Guid.NewGuid():N}@africagoldenbank.com", RoleNames.AdministrateurIT);
        var author = await db.Employes.Where(e => e.UtilisateurId == userId).Select(e => e.Id).SingleAsync();

        var result = await import.ImporterDossierAsync(null, type.Id, author, true, "AUD", "Autre");

        Assert.Equal(1, result.NombreDejaImportes);
        Assert.Equal(0, result.NombreEchecs);
        Assert.Equal(1, result.NombreImportes);
        Assert.Contains(result.Messages, m => m.Contains("NSE-0001") && m.Contains("déjà importé"));
        Assert.Single(Directory.GetFiles(Path.Combine(host.Root, "document"), "*", SearchOption.AllDirectories)); // the refused line's copy was removed
    }
}
