using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1: ZIP numbering never reuses a file that exists, and the ZIP's hash is recorded and matches the stored file.</summary>
[Collection(GedCollection.Name)]
public sealed class ArchiveZipIntegrityTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private async Task<ArchiveZip> BuildZipAsync(AccessDataset data)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var documents = await db.Documents.Include(d => d.Versions).Where(d => d.Id == data.Documents["D1"]).ToListAsync();

        var result = await scope.ServiceProvider.GetRequiredService<IArchiveZipService>().CreerPourArchivageMasseAsync(documents, null, null);
        return result.Archive;
    }

    [Fact]
    public async Task The_ZIP_hash_is_recorded_and_matches_the_file_on_the_share()
    {
        var data = await AccessDataset.CreateAsync(fixture);

        var zip = await BuildZipAsync(data);

        Assert.Equal(64, zip.Sha256!.Length);
        var onShare = Path.Combine(Root, zip.CheminFichier.Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(zip.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(onShare))));
    }

    [Fact]
    public async Task A_number_whose_file_already_exists_on_the_share_is_skipped_and_the_file_is_untouched()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var year = fixture.Factory.Clock.GetLocalNow().Year; // the year the application numbers its ZIP files in (not the machine's)
        var existing = Path.Combine(Root, "archive", $"ARCHIVE_DOCUMENTS_{year}_0001.zip"); // left by a restore of the share
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        await File.WriteAllBytesAsync(existing, "a zip the database does not know"u8.ToArray());

        var zip = await BuildZipAsync(data);

        Assert.Equal(2, zip.Numero);
        Assert.Equal("a zip the database does not know", await File.ReadAllTextAsync(existing));
    }
}
