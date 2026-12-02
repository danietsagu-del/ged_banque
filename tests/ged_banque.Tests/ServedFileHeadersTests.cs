using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan items 1.11 and 2.4: every point that serves a stored file streams it with the right Content-Disposition, nosniff and no-store.</summary>
[Collection(GedCollection.Name)]
public sealed class ServedFileHeadersTests(GedFixture fixture) : IAsyncLifetime
{
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static void AssertSafeHeaders(HttpResponseMessage response)
    {
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Downloads_are_attachments_with_a_clean_name_and_previews_are_inline_without_a_name_on_every_serving_point()
    {
        var data = await AccessDataset.CreateAsync(fixture);
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateAdminAsync(email);
        var client = fixture.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var versionId = data.Versions["D1"];

        // A document version.
        var download = await client.GetAsync($"/Documents/Telecharger?versionId={versionId}");
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("attachment", download.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal($"{data.Prefix}D1_v1.pdf", download.Content.Headers.ContentDisposition?.FileNameStar ?? download.Content.Headers.ContentDisposition?.FileName);
        AssertSafeHeaders(download);

        var preview = await client.GetAsync($"/Documents/PrevisualiserFlux?versionId={versionId}");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal("inline", preview.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Null(preview.Content.Headers.ContentDisposition?.FileName); // no name: nothing for the browser to save under
        Assert.Equal("application/pdf", preview.Content.Headers.ContentType?.MediaType);
        AssertSafeHeaders(preview);

        // The user guide.
        var html = await (await client.GetAsync("/GuideUtilisation/Gerer")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent("Guide"), "Titre" }, { new StringContent("d"), "Description" } };
        var file = new ByteArrayContent("%PDF-1.4 guide"u8.ToArray());
        file.Headers.ContentType = new("application/pdf");
        form.Add(file, "Fichier", "mon guide.pdf");
        Assert.Equal(HttpStatusCode.Redirect, (await client.PostAsync("/GuideUtilisation/Gerer", form)).StatusCode);

        var guide = await client.GetAsync("/GuideUtilisation/Telecharger");
        Assert.Equal(HttpStatusCode.OK, guide.StatusCode);
        Assert.Equal("attachment", guide.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("guide", guide.Content.Headers.ContentDisposition?.FileNameStar ?? guide.Content.Headers.ContentDisposition?.FileName);
        AssertSafeHeaders(guide);

        var guideFlow = await client.GetAsync("/GuideUtilisation/PrevisualiserFlux");
        Assert.Equal(HttpStatusCode.OK, guideFlow.StatusCode);
        Assert.Equal("inline", guideFlow.Content.Headers.ContentDisposition?.DispositionType);
        AssertSafeHeaders(guideFlow);
    }
}
