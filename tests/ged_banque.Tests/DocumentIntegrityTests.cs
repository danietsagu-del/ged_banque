using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1: publication races leave one active version, hashes are stored, the archiving flow is recorded.</summary>
[Collection(GedCollection.Name)]
public sealed class DocumentIntegrityTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<(HttpClient Client, string Token)> EditorAsync()
    {
        var email = $"ed-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.Editeur, "AUD");
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        return (client, Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    }

    private static Task<HttpResponseMessage> Publish(HttpClient client, string token, Guid documentId)
    {
        var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(documentId.ToString()), "DocumentId" } };
        var file = new ByteArrayContent("%PDF-1.4 version"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        content.Add(file, "Fichier", "v.pdf");
        return client.PostAsync("/Documents/PublierNouvelleVersion", content);
    }

    [Fact]
    public async Task Simultaneous_publications_leave_exactly_one_active_version_with_unique_numbers_and_a_stored_hash()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (client, token) = await EditorAsync();
        var document = data.Documents["D1"];

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Publish(client, token, document)));

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var versions = await db.Versions.AsNoTracking().Where(v => v.DocumentId == document).ToListAsync();
        Assert.Equal(1, versions.Count(v => v.EstActive));
        Assert.Equal(versions.Count, versions.Select(v => v.NumeroVersion).Distinct().Count());
        Assert.True(versions.Count >= 2); // at least one publication went through

        var published = versions.Where(v => v.NumeroVersion > 1).ToList();
        Assert.All(published, v => { Assert.Equal(64, v.Sha256!.Length); Assert.Equal(16, v.SizeBytes); });
        Assert.NotNull((await db.Documents.AsNoTracking().SingleAsync(d => d.Id == document)).LastPublishedAt);
    }

    [Fact]
    public async Task Archiving_and_reactivating_record_how_the_document_was_archived()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var (client, token) = await EditorAsync();
        var document = data.Documents["D1"];
        var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token });

        await client.PostAsync($"/Documents/Archiver/{document}", form);
        using (var scope = fixture.Services.CreateScope())
        {
            var archived = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Documents.AsNoTracking().SingleAsync(d => d.Id == document);
            Assert.Equal(ArchivedVia.Single, archived.ArchivedVia);
        }

        await client.PostAsync($"/Documents/Desarchiver/{document}", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
        using var scope2 = fixture.Services.CreateScope();
        Assert.Equal(ArchivedVia.None, (await scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>().Documents.AsNoTracking().SingleAsync(d => d.Id == document)).ArchivedVia);
    }
}
