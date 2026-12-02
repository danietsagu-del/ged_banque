using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1, "Remplacement du guide": the superseded file is deleted explicitly, never left on the share unreferenced.</summary>
[Collection(GedCollection.Name)]
public sealed class GuideReplacementTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private string Root => fixture.Services.GetRequiredService<IConfiguration>()["StockageFichiers:CheminRacine"]!;

    private static Task<HttpResponseMessage> Publish(HttpClient client, string token, string title, string content)
    {
        var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(title), "Titre" }, { new StringContent("d"), "Description" } };
        var file = new ByteArrayContent(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 " + content));
        file.Headers.ContentType = new("application/pdf");
        form.Add(file, "Fichier", "guide.pdf");
        return client.PostAsync("/GuideUtilisation/Gerer", form);
    }

    [Fact]
    public async Task Replacing_the_guide_deletes_the_old_file_and_keeps_exactly_one()
    {
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/GuideUtilisation/Gerer")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var folder = Path.Combine(Root, "document", "GuideUtilisation");
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); // the share is shared by the tests of the collection

        Assert.Equal(HttpStatusCode.Redirect, (await Publish(client, token, "Guide", "first")).StatusCode);
        var first = Assert.Single(Directory.GetFiles(folder));

        Assert.Equal(HttpStatusCode.Redirect, (await Publish(client, token, "Guide", "second")).StatusCode);

        var remaining = Assert.Single(Directory.GetFiles(folder));
        Assert.NotEqual(first, remaining);
        Assert.Contains("second", await File.ReadAllTextAsync(remaining));
        using var scope = fixture.Services.CreateScope();
        var recorded = (await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().GuidesUtilisation.AsNoTracking().SingleAsync()).CheminFichier;
        Assert.EndsWith(Path.GetFileName(remaining), recorded);
    }
}
