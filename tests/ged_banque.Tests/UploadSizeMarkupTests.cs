using System.Text.RegularExpressions;
using ged_banque.Infrastructure;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.11: every upload form tells the browser the size limit, so a file that is too big is refused before it is sent.</summary>
[Collection(GedCollection.Name)]
public sealed class UploadSizeMarkupTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_four_upload_forms_carry_the_server_limit_and_the_script_enforces_it()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);

        foreach (var url in new[] { "/Documents/Create", "/espace/notes-de-service/Importer", "/GuideUtilisation/Gerer", $"/Documents/PublierNouvelleVersion/{data.Documents["D1"]}" })
        {
            var html = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
            var input = Regex.Match(html, "<input[^>]*type=\"file\"[^>]*>").Value;
            Assert.Contains($"data-max-bytes=\"{UploadLimits.MultipartBytes}\"", input);
        }

        var script = await (await client.GetAsync("/js/site.js")).Content.ReadAsStringAsync();
        Assert.Contains("data-max-bytes", script);
        Assert.Contains("e.preventDefault()", script);
    }
}
