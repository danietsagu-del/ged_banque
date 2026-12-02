using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The fingerprint of a publication: the browser sends the SHA-256 it computed of the chosen file, the server compares it with the
/// one of what it received BEFORE anything is saved, and the document page shows the stored fingerprint of each version.
/// </summary>
public sealed class UploadFingerprintTests
{
    private static readonly byte[] Content = "%PDF-1.4 fingerprint test"u8.ToArray();
    private static string HashOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static readonly string Right = HashOf(Content);
    private static readonly string Wrong = HashOf("%PDF-1.4 another file"u8.ToArray());

    private const string MismatchMessage = "Le fichier reçu ne correspond pas au fichier choisi : renvoyez-le.";
    private const string MalformedMessage = "Empreinte invalide.";

    // ---- the rule ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Nothing_declared_is_accepted_whatever_the_server_hash_is(string? declared)
    {
        Assert.Null(ClientFingerprint.Error(declared, Right));
    }

    [Fact]
    public void An_equal_fingerprint_is_accepted_in_any_case_and_a_different_one_is_refused()
    {
        Assert.Null(ClientFingerprint.Error(Right, Right));
        Assert.Null(ClientFingerprint.Error(Right.ToUpperInvariant(), Right));
        Assert.Null(ClientFingerprint.Error(Right, Right.ToUpperInvariant()));
        Assert.Equal(MismatchMessage, ClientFingerprint.Error(Wrong, Right));
        // One digit of difference is enough.
        var oneDigit = (Right[0] == 'a' ? 'b' : 'a') + Right[1..];
        Assert.Equal(MismatchMessage, ClientFingerprint.Error(oneDigit, Right));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("   ")]
    [InlineData("zz")]
    public void A_declaration_that_is_not_64_hexadecimal_characters_is_invalid(string declared)
    {
        Assert.Equal(MalformedMessage, ClientFingerprint.Error(declared, Right));
    }

    [Fact]
    public void Length_and_alphabet_are_both_checked_before_the_comparison()
    {
        Assert.Equal(MalformedMessage, ClientFingerprint.Error(Right[..63], Right));
        Assert.Equal(MalformedMessage, ClientFingerprint.Error(Right + "0", Right));
        Assert.Equal(MalformedMessage, ClientFingerprint.Error("g" + Right[1..], Right));
        Assert.Equal(MalformedMessage, ClientFingerprint.Error(Right[..63] + " ", Right));
    }

    [Fact]
    public void Only_a_mismatch_is_an_anomaly_and_it_names_the_file()
    {
        Assert.Contains("« note.pdf »", ClientFingerprint.AnomalyFor(MismatchMessage, "note.pdf"));
        Assert.Null(ClientFingerprint.AnomalyFor(MalformedMessage, "note.pdf"));
        Assert.Null(ClientFingerprint.AnomalyFor(null, "note.pdf"));
        Assert.Equal(8, (int)TypeAnomalie.EmpreinteNonConforme); // stored as a number: never renumbered
        Assert.Equal("Empreinte de fichier non conforme", ged_banque.Services.Compliance.AnomalyLabels.For(TypeAnomalie.EmpreinteNonConforme));
    }

    [Fact]
    public async Task The_upload_form_of_the_rule_reads_the_file_only_when_a_fingerprint_is_declared()
    {
        int opened = 0;
        Stream Open() { opened++; return new MemoryStream(Content); }

        Assert.Null(await ClientFingerprint.ErrorAsync(null, Open));
        Assert.Null(await ClientFingerprint.ErrorAsync("", Open));
        Assert.Equal(MalformedMessage, await ClientFingerprint.ErrorAsync("abc", Open)); // refused without reading the file
        Assert.Equal(0, opened);

        Assert.Null(await ClientFingerprint.ErrorAsync(Right, Open));
        Assert.Null(await ClientFingerprint.ErrorAsync(Right.ToUpperInvariant(), Open));
        Assert.Equal(MismatchMessage, await ClientFingerprint.ErrorAsync(Wrong, Open));
        Assert.Equal(3, opened);
    }

    // ---- the pages ----

    private static async Task<HttpClient> EditorAsync(IsolatedHost host, string direction = "AUD")
    {
        var email = $"empreinte-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.Editeur, direction);
        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return client;
    }

    private static async Task<string> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static string Token(string html) => Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

    /// <summary>Every file in the storage spaces of the host (documents, archives, upload buffer): a refused publication leaves none.</summary>
    private static List<string> StoredFiles(IsolatedHost host) =>
        new[] { "document", "archive", "temporaire" }.Select(space => Path.Combine(host.Root, space)).Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)).ToList();

    private static async Task<(HttpResponseMessage Response, string Body)> CreateAsync(IsolatedHost host, HttpClient client, string title, string? fingerprint)
    {
        var token = Token(await PageAsync(client, "/espace/notes-de-service/Create"));
        await using var db = host.NewContext();
        var category = await db.Categories.AsNoTracking().Where(c => c.TypeDocument.CodeReference == "NSE").Select(c => c.Id).FirstAsync();
        var direction = await db.Directions.AsNoTracking().Where(d => d.Code == "AUD").Select(d => d.Id).SingleAsync();
        var form = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(title), "Titre" },
            { new StringContent(category.ToString()), "CategorieId" }, { new StringContent(direction.ToString()), "DirectionId" },
            { new StringContent("true"), "VisibleParTous" }
        };
        if (fingerprint != null) form.Add(new StringContent(fingerprint), "EmpreinteClient");
        var file = new ByteArrayContent(Content);
        file.Headers.ContentType = new("application/pdf");
        form.Add(file, "Fichier", "note.pdf");

        var response = await client.PostAsync("/espace/notes-de-service/Create", form);
        return (response, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    private static async Task<(HttpResponseMessage Response, string Body)> NewVersionAsync(HttpClient client, Guid documentId, string? fingerprint)
    {
        var token = Token(await PageAsync(client, $"/Documents/PublierNouvelleVersion/{documentId}"));
        var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(documentId.ToString()), "DocumentId" } };
        if (fingerprint != null) form.Add(new StringContent(fingerprint), "EmpreinteClient");
        var file = new ByteArrayContent(Content);
        file.Headers.ContentType = new("application/pdf");
        form.Add(file, "Fichier", "v2.pdf");

        var response = await client.PostAsync("/Documents/PublierNouvelleVersion", form);
        return (response, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task A_wrong_or_malformed_fingerprint_refuses_a_new_document_and_nothing_is_saved()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var editor = await EditorAsync(host);

        foreach (var (title, declared, message) in new[] { ("Refusé empreinte invalide", "not-a-hash", MalformedMessage), ("Refusé empreinte différente", Wrong, MismatchMessage) })
        {
            var (response, body) = await CreateAsync(host, editor, title, declared);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // the form again, like any other refusal of the file
            Assert.Contains(message, body);
            Assert.Equal(0, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM Documents WHERE Titre = '{title}'"));
            Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Versions"));
            Assert.Empty(StoredFiles(host));
        }

        await using var db = host.NewContext();
        Assert.Empty(await db.Notifications.AsNoTracking().ToListAsync());
        // The mismatch (the bytes received are not the ones the browser hashed) is an anomaly; the malformed form is not.
        var anomaly = Assert.Single(await db.AnomaliesLog.AsNoTracking().ToListAsync());
        Assert.Equal(TypeAnomalie.EmpreinteNonConforme, anomaly.TypeAnomalie);
        Assert.Contains("ne correspond pas à l'empreinte calculée dans le navigateur", anomaly.Description);
        Assert.Null(anomaly.DocumentId);
    }

    [Fact]
    public async Task The_right_fingerprint_publishes_a_new_document_in_any_case_and_a_missing_one_is_accepted()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var editor = await EditorAsync(host);

        foreach (var (title, declared) in new (string, string?)[] { ("Bonne empreinte", Right), ("Bonne empreinte majuscules", Right.ToUpperInvariant()), ("Sans empreinte", null), ("Empreinte vide", "") })
        {
            var (response, body) = await CreateAsync(host, editor, title, declared);

            Assert.True(response.StatusCode == HttpStatusCode.Redirect, $"{title}: {body}");
            await using var db = host.NewContext();
            var document = await db.Documents.AsNoTracking().Include(d => d.Versions).SingleAsync(d => d.Titre == title);
            var version = Assert.Single(document.Versions);
            Assert.Equal(Right, version.Sha256); // the server's own hash is what is stored, whatever was declared
            Assert.Equal(Content.Length, version.SizeBytes);
        }
        Assert.Equal(4, StoredFiles(host).Count);
    }

    [Fact]
    public async Task A_wrong_or_malformed_fingerprint_refuses_a_new_version_and_nothing_is_saved()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note à versionner");
        var editor = await EditorAsync(host);

        foreach (var (declared, message) in new[] { ("not-a-hash", MalformedMessage), (Wrong, MismatchMessage) })
        {
            var (response, body) = await NewVersionAsync(editor, doc.DocumentId, declared);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(message, body);
            Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM Versions WHERE DocumentId = '{doc.DocumentId}'"));
            Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM Versions WHERE DocumentId = '{doc.DocumentId}' AND EstActive = 1")); // v1 stays the active one
            Assert.Empty(StoredFiles(host));
        }
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Notifications"));
        // One anomaly, for the mismatch only, tied to the document.
        Assert.Equal(1, await host.ScalarAsync<int>($"SELECT COUNT(*) FROM AnomaliesLog WHERE TypeAnomalie = {(int)TypeAnomalie.EmpreinteNonConforme} AND DocumentId = '{doc.DocumentId}'"));
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM AnomaliesLog"));
    }

    [Fact]
    public async Task The_right_fingerprint_publishes_a_new_version_and_a_missing_one_is_accepted()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note versionnée");
        var editor = await EditorAsync(host);

        foreach (var declared in new string?[] { Right, null, Right.ToUpperInvariant() })
        {
            var (response, body) = await NewVersionAsync(editor, doc.DocumentId, declared);
            Assert.True(response.StatusCode == HttpStatusCode.Redirect, body);
        }

        await using var db = host.NewContext();
        var versions = await db.Versions.AsNoTracking().Where(v => v.DocumentId == doc.DocumentId).OrderBy(v => v.NumeroVersion).ToListAsync();
        Assert.Equal([1, 2, 3, 4], versions.Select(v => v.NumeroVersion));
        Assert.All(versions.Skip(1), v => Assert.Equal(Right, v.Sha256));
        Assert.Equal(3, StoredFiles(host).Count);
    }

    [Fact]
    public async Task The_publication_forms_carry_the_checks_panel_the_hidden_field_and_the_module()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note du formulaire");
        var editor = await EditorAsync(host);

        foreach (var url in new[] { "/espace/notes-de-service/Create", $"/Documents/PublierNouvelleVersion/{doc.DocumentId}" })
        {
            var page = await PageAsync(editor, url);

            Assert.Matches("<input[^>]*type=\"file\"[^>]*id=\"Fichier\"|<input[^>]*id=\"Fichier\"[^>]*type=\"file\"", page);
            Assert.Matches($"<div class=\"ged-upload-checks[^\"]*\" data-upload-checks-for=\"Fichier\" data-max-bytes=\"{ged_banque.Infrastructure.UploadLimits.MultipartBytes}\">", page);
            // Only the short summary line is a live region, never the panel with the detailed list.
            Assert.Matches("<p class=\"visually-hidden\" aria-live=\"polite\" data-upload-checks-summary></p>", page);
            Assert.DoesNotMatch("<div class=\"ged-upload-checks[^>]*aria-live", page);
            Assert.Matches("<input type=\"hidden\" name=\"EmpreinteClient\"[^>]*/?>", page);
            Assert.Matches("<script type=\"module\" src=\"/js/upload/upload-checks\\.mjs\\?v=[^\"]+\"></script>", page);
            Assert.Contains("<noscript>", page[page.IndexOf("ged-upload-checks", StringComparison.Ordinal)..]);
            // The panel sits inside the publication form, before its submit button.
            Assert.True(page.IndexOf("ged-upload-checks", StringComparison.Ordinal) < page.IndexOf("type=\"submit\"", page.IndexOf("ged-upload-checks", StringComparison.Ordinal), StringComparison.Ordinal));
        }

        var module = await editor.GetAsync("/js/upload/upload-checks.mjs");
        Assert.Equal(HttpStatusCode.OK, module.StatusCode);
        Assert.Equal("text/javascript", module.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_document_page_shows_the_stored_fingerprint_of_each_version_that_has_one()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var doc = await PublishedDocuments.CreateAsync(host, "Note empreintée"); // version 1 has no stored fingerprint (an older version)
        var editor = await EditorAsync(host);

        var before = WebUtility.HtmlDecode(await PageAsync(editor, $"/Documents/Details/{doc.DocumentId}"));
        Assert.DoesNotContain("Empreinte SHA-256", before);

        Assert.Equal(HttpStatusCode.Redirect, (await NewVersionAsync(editor, doc.DocumentId, Right)).Response.StatusCode);
        var after = WebUtility.HtmlDecode(await PageAsync(editor, $"/Documents/Details/{doc.DocumentId}"));

        Assert.Single(Regex.Matches(after, "Empreinte SHA-256 :")); // v2 only: v1 has none, nothing is shown for it
        Assert.Matches($"Empreinte SHA-256 : <code class=\"font-monospace text-break\">{Right}</code>", after);
        var stored = await host.ScalarAsync<string>($"SELECT Sha256 FROM Versions WHERE DocumentId = '{doc.DocumentId}' AND NumeroVersion = 2");
        Assert.Equal(Right, stored);

        // A second version with its own content shows its own fingerprint beside the first one.
        await host.ScalarAsync<int>($"UPDATE Versions SET Sha256 = '{Wrong}' WHERE DocumentId = '{doc.DocumentId}' AND NumeroVersion = 1; SELECT 1");
        var both = WebUtility.HtmlDecode(await PageAsync(editor, $"/Documents/Details/{doc.DocumentId}"));
        Assert.Equal(2, Regex.Matches(both, "Empreinte SHA-256 :").Count);
        Assert.Contains(Wrong, both);
        Assert.Contains(Right, both);
    }
}
