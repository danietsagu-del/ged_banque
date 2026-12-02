using System.Net;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.1, "fuites dans les vues": the ZIP block of Details (names and paths of archives) is for the editor of the document's direction and administrators only.</summary>
[Collection(GedCollection.Name)]
public sealed class DetailsLeakTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<HttpClient> SignInAsync(string role, string directionCode)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, role, directionCode);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        return client;
    }

    [Fact]
    public async Task The_archive_block_of_the_details_page_shows_only_to_the_editor_of_the_direction_and_to_administrators()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var documentId = data.Documents["D1"]; // public document
        string zipName = "ARCHIVE_SECRET_NAME_2026_0001.zip", directionCode;
        using (var scope = fixture.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var document = await db.Documents.Include(d => d.Direction).SingleAsync(d => d.Id == documentId);
            directionCode = document.Direction.Code;
            var zip = new ArchiveZip { NomFichier = zipName, CheminFichier = "archive/" + zipName, Annee = 2026, Numero = 1, SegmentType = "T", DateArchivage = DateTime.Now };
            db.ArchivesZip.Add(zip);
            db.EntreesArchiveZip.Add(new EntreeArchiveZip { ArchiveZipId = zip.Id, DocumentId = documentId, NomFichierDansZip = "x.pdf", ReferenceDocument = document.Reference, NumeroVersion = 1 });
            await db.SaveChangesAsync();
        }

        async Task<string> Details(HttpClient client)
        {
            var response = await client.GetAsync($"/Documents/Details/{documentId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync();
        }

        Assert.DoesNotContain(zipName, await Details(await SignInAsync(RoleNames.AgentBancaire, directionCode)));
        Assert.Contains(zipName, await Details(await SignInAsync(RoleNames.Editeur, directionCode)));
        Assert.Contains(zipName, await Details(await SignInAsync(RoleNames.AdministrateurIT, directionCode)));

        var otherDirection = await DifferentDirectionAsync(directionCode);
        Assert.DoesNotContain(zipName, await Details(await SignInAsync(RoleNames.Editeur, otherDirection))); // an editor of ANOTHER direction does not see it either
    }

    private async Task<string> DifferentDirectionAsync(string code)
    {
        using var scope = fixture.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Directions.AsNoTracking().FirstAsync(d => d.Code != code)).Code;
    }
}
