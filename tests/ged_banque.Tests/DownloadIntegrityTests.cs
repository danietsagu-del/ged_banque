using System.Net;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1: a missing, empty or truncated file is never served and is reported; a file in the neighbouring space is served and reported.</summary>
[Collection(GedCollection.Name)]
public sealed class DownloadIntegrityTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private async Task<(HttpClient Client, AccessDataset Data)> ReaderAsync()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.Editeur);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        return (client, data);
    }

    private async Task UpdateVersionAsync(Guid versionId, Action<ged_banque.Models.VersionDocument> change)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var version = await db.Versions.SingleAsync(v => v.Id == versionId);
        change(version);
        await db.SaveChangesAsync();
    }

    private async Task<int> AnomaliesAsync(Guid documentId)
    {
        using var scope = fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AnomaliesLog
            .CountAsync(a => a.DocumentId == documentId && a.TypeAnomalie == TypeAnomalie.IncoherenceStockage);
    }

    [Fact]
    public async Task A_file_with_the_recorded_size_is_served()
    {
        var (client, data) = await ReaderAsync();
        await UpdateVersionAsync(data.Versions["D1"], v => v.SizeBytes = "%PDF-1.4 test"u8.Length);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/Documents/Telecharger?versionId={data.Versions["D1"]}")).StatusCode);
        Assert.Equal(0, await AnomaliesAsync(data.Documents["D1"]));
    }

    [Fact]
    public async Task A_truncated_file_is_refused_for_download_and_preview_and_reported()
    {
        var (client, data) = await ReaderAsync();
        await UpdateVersionAsync(data.Versions["D1"], v => v.SizeBytes = 5000); // the share holds 13 bytes

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Documents/Telecharger?versionId={data.Versions["D1"]}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Documents/PrevisualiserFlux?versionId={data.Versions["D1"]}")).StatusCode);
        Assert.Equal(1, await AnomaliesAsync(data.Documents["D1"])); // one report, not one per attempt
    }

    [Fact]
    public async Task An_empty_file_is_refused_even_when_no_size_was_recorded()
    {
        var (client, data) = await ReaderAsync();
        await File.WriteAllBytesAsync(Path.Combine(Root, "document", $"{data.Prefix}D1", "f.pdf"), []);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Documents/Telecharger?versionId={data.Versions["D1"]}")).StatusCode);
        Assert.Equal(1, await AnomaliesAsync(data.Documents["D1"]));
    }

    [Fact]
    public async Task A_file_found_only_in_the_neighbouring_space_is_served_and_reported()
    {
        var (client, data) = await ReaderAsync();
        var from = Path.Combine(Root, "document", $"{data.Prefix}D1", "f.pdf");
        var to = Path.Combine(Root, "archive", $"{data.Prefix}D1", "f.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to); // moved, but the row still says document/

        var response = await client.GetAsync($"/Documents/Telecharger?versionId={data.Versions["D1"]}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("%PDF-1.4 test", await response.Content.ReadAsStringAsync());
        Assert.Equal(1, await AnomaliesAsync(data.Documents["D1"]));
    }

    [Fact]
    public async Task A_file_missing_from_both_spaces_is_a_404()
    {
        var (client, data) = await ReaderAsync();
        File.Delete(Path.Combine(Root, "document", $"{data.Prefix}D1", "f.pdf"));

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/Documents/Telecharger?versionId={data.Versions["D1"]}")).StatusCode);
    }
}
