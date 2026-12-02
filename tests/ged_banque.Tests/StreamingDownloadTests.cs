using System.Net;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.4: downloads are streamed, accept ranges, and are audited once.</summary>
[Collection(GedCollection.Name)]
public sealed class StreamingDownloadTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task A_download_has_a_clean_attachment_name_supports_ranges_and_is_audited_once()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var email = $"agent-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.Editeur);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var url = $"/Documents/Telecharger?versionId={data.Versions["D1"]}";

        var full = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("attachment", full.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{data.Prefix}D1_v1.pdf", full.Content.Headers.ContentDisposition?.FileNameStar ?? full.Content.Headers.ContentDisposition?.FileName);
        Assert.Contains("bytes", full.Headers.AcceptRanges.ToString());
        Assert.Equal("nosniff", full.Headers.GetValues("X-Content-Type-Options").Single());

        // A follow-up range request (a resume, a player): partial content, and NO second audit row.
        using var ranged = new HttpRequestMessage(HttpMethod.Get, url);
        ranged.Headers.Range = new(4, null);
        var partial = await client.SendAsync(ranged);
        Assert.Equal(HttpStatusCode.PartialContent, partial.StatusCode);

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.TypeAction == TypeActionAudit.TelechargementDocument && a.DocumentId == data.Documents["D1"]));

        // A range that starts at 0 is a download of its own and is audited.
        using var fromStart = new HttpRequestMessage(HttpMethod.Get, url);
        fromStart.Headers.Range = new(0, 3);
        await client.SendAsync(fromStart);
        using var scope2 = fixture.Services.CreateScope();
        Assert.Equal(2, await scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs
            .CountAsync(a => a.TypeAction == TypeActionAudit.TelechargementDocument && a.DocumentId == data.Documents["D1"]));
    }
}
