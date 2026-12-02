using ged_banque.Data;
using ged_banque.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ged_banque.Tests.Infrastructure;

/// <summary>The documents D1..D9 of the access matrix, each with one active version whose file exists on disk.</summary>
public sealed record AccessDataset(string Prefix, Dictionary<string, Guid> Documents, Dictionary<string, Guid> Versions)
{
    public static async Task<AccessDataset> CreateAsync(GedFixture fixture)
    {
        var prefix = await AccessPolicyMatrixTests.CreateDocumentsAsync(fixture);
        var root = fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var documents = await db.Documents.Where(d => d.Reference.StartsWith(prefix))
            .ToDictionaryAsync(d => d.Reference[prefix.Length..], d => d.Id);

        var versions = new Dictionary<string, Guid>();
        foreach (var (key, id) in documents)
        {
            var logical = $"document/{prefix}{key}/f.pdf";
            var physical = Path.Combine(root, logical.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
            await File.WriteAllBytesAsync(physical, "%PDF-1.4 test"u8.ToArray());

            var version = new VersionDocument
            {
                DocumentId = id, NumeroVersion = 1, DateDebutValidite = DateTime.Now, CheminFichier = logical, EstActive = true
            };
            db.Versions.Add(version);
            versions[key] = version.Id;
        }

        await db.SaveChangesAsync();
        return new AccessDataset(prefix, documents, versions);
    }

    public async Task<Dictionary<string, Document>> LoadAsync(GedFixture fixture)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Documents.AsNoTracking().Include(d => d.Versions).Include(d => d.DirectionsAutorisees)
            .Where(d => d.Reference.StartsWith(Prefix))
            .ToDictionaryAsync(d => d.Reference[Prefix.Length..]);
    }
}
