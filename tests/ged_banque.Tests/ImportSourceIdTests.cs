using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.6: the import confirmation carries a server-resolved id, never a path.</summary>
public sealed class ImportSourceIdTests
{
    private static async Task<(IsolatedHost Host, HttpClient Client, string Token)> SetUpAsync()
    {
        var source = Path.Combine(Path.GetTempPath(), "ged_import_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "one.pdf"), "%PDF-1.4 one");
        var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["ImportationHistorique:CheminRacineFichiers"] = source });
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/espace/notes-de-service/Importer")).Content.ReadAsStringAsync();
        return (host, client, Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    }

    [Fact]
    public async Task The_confirmation_form_carries_an_id_and_only_a_file_saved_by_the_application_can_be_imported()
    {
        var (host, client, token) = await SetUpAsync();
        await using var _ = host;
        var csv = "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\nIMP-1;Un titre;Autre;AUD;01/01/2020;En ligne;;one.pdf;TOUS\r\n";
        var upload = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        upload.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "fichierSource", "import.csv");

        var analysis = await (await client.PostAsync("/espace/notes-de-service/AnalyserImport", upload)).Content.ReadAsStringAsync();
        var id = Regex.Match(analysis, "name=\"identifiantImport\" value=\"([0-9a-f-]{36})\"").Groups[1].Value;
        Assert.NotEmpty(id);                                         // an id is posted back...
        Assert.DoesNotContain("name=\"cheminSourceTemporaire\"", analysis); // ...never a path

        Task<HttpResponseMessage> Confirm(string value) => client.PostAsync("/espace/notes-de-service/ConfirmerImport",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token, ["identifiantImport"] = value }));

        // An id the server never issued, and a path-like value, designate nothing.
        foreach (var forged in new[] { Guid.NewGuid().ToString(), "temporaire/Demande_1/secret.pdf", "../../web.config" })
        {
            var refused = await Confirm(forged);
            Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        }

        await using (var db = host.NewContext())
            Assert.Equal(0, await db.Documents.CountAsync());

        // The genuine id imports the line.
        Assert.Equal(HttpStatusCode.Redirect, (await Confirm(id)).StatusCode);
        await using var final = host.NewContext();
        Assert.Equal(1, await final.Documents.CountAsync(d => d.Reference == "IMP-1"));
    }
}
