using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using ged_banque.Controllers;
using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.11: size limits, content checks, antivirus verdicts, clean display names.</summary>
public sealed class UploadSecurityTests
{
    private static byte[] Bytes(params byte[] b) => b;

    [Theory]
    [InlineData("a.pdf", "%PDF-1.7 rest", true)]
    [InlineData("a.pdf", "MZ this is an executable", false)]
    [InlineData("a.exe", "MZ", false)]
    [InlineData("a.gif", "GIF89a....", true)]
    [InlineData("a.docx", "PK\u0003\u0004....", true)]
    public void The_content_must_match_the_announced_format(string name, string content, bool expected)
    {
        var header = Encoding.Latin1.GetBytes(content);
        Assert.Equal(expected, FileContentValidator.Validate(name, header, header.Length) is null);
    }

    [Fact]
    public void Real_signatures_of_every_format_are_accepted_and_a_zero_byte_file_is_refused()
    {
        Assert.Null(FileContentValidator.Validate("a.png", Bytes(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0), 9));
        Assert.Null(FileContentValidator.Validate("a.jpg", Bytes(0xFF, 0xD8, 0xFF, 0xE0), 4));
        Assert.Null(FileContentValidator.Validate("a.doc", Bytes(0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1), 8));
        Assert.Null(FileContentValidator.Validate("a.mp3", "ID3"u8.ToArray(), 3));
        Assert.Null(FileContentValidator.Validate("a.wav", "RIFF\0\0\0\0WAVEfmt "u8.ToArray(), 16));
        Assert.Null(FileContentValidator.Validate("a.mp4", Bytes(0, 0, 0, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D), 12));
        Assert.NotNull(FileContentValidator.Validate("a.pdf", [], 0));
    }

    [Fact]
    public void A_display_name_loses_control_and_direction_override_characters_and_is_capped()
    {
        var hostile = "rapport‮fdp.exe\u0007\n" + new string('x', 300);

        var clean = FileContentValidator.DisplayName(hostile);

        Assert.DoesNotContain('‮', clean);
        Assert.DoesNotContain('\u0007', clean);
        Assert.DoesNotContain('\n', clean);
        Assert.Equal(200, clean.Length);
        Assert.Equal("fichier", FileContentValidator.DisplayName("‮\u0001"));
    }

    [Fact]
    public void The_four_upload_actions_carry_the_request_size_limits()
    {
        var actions = new (Type Controller, string Action)[]
        {
            (typeof(DocumentsController), "Create"), (typeof(DocumentsController), "PublierNouvelleVersion"),
            (typeof(DocumentsController), "AnalyserImport"), (typeof(GuideUtilisationController), "Gerer")
        };

        foreach (var (controller, action) in actions)
        {
            var post = controller.GetMethods().Single(m => m.Name == action && m.GetCustomAttribute<HttpPostAttribute>() != null);
            Assert.Equal(UploadLimits.RequestBytes, (post.GetCustomAttribute<RequestSizeLimitAttribute>() as IRequestSizeLimitMetadata)?.MaxRequestBodySize);
            Assert.Equal(UploadLimits.MultipartBytes, post.GetCustomAttribute<RequestFormLimitsAttribute>()?.MultipartBodyLengthLimit);
        }
    }

    private sealed class FakeScanner(ScanVerdict verdict) : IAntivirusScanner
    {
        public bool IsEnabled => true;
        public int Scans;
        public Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default)
        {
            Scans++;
            Assert.True(File.Exists(localPath)); // a LOCAL copy exists during the scan
            return Task.FromResult(verdict);
        }
    }

    private static IFormFile Pdf(string name = "ok.pdf", string content = "%PDF-1.4 body")
    {
        var bytes = Encoding.Latin1.GetBytes(content);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "f", name);
    }

    [Theory]
    [InlineData(ScanVerdict.Clean, true)]
    [InlineData(ScanVerdict.Threat, false)]
    [InlineData(ScanVerdict.Unavailable, false)]
    public async Task The_antivirus_verdict_decides_and_a_threat_is_recorded_and_alerted(ScanVerdict verdict, bool accepted)
    {
        var scanner = new FakeScanner(verdict);
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["Security:AlertEmail"] = "securite@africagoldenbank.com" },
            services => { services.RemoveAll<IAntivirusScanner>(); services.AddSingleton<IAntivirusScanner>(scanner); });
        _ = host.Factory.Server;
        using var scope = host.Services.CreateScope();
        var gate = scope.ServiceProvider.GetRequiredService<IUploadGate>();

        var refusal = await gate.CheckAsync(Pdf(), null);

        Assert.Equal(accepted, refusal is null);
        Assert.Equal(1, scanner.Scans);
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(!accepted, await db.AnomaliesLog.AnyAsync(a => a.TypeAnomalie == TypeAnomalie.FichierInterdit));
        Assert.Equal(verdict == ScanVerdict.Threat, await db.CourrielsSortants.AnyAsync(c => c.Destinataire == "securite@africagoldenbank.com"));
        Assert.Empty(Directory.GetFiles(Path.GetTempPath(), "ged_scan_*")); // the local copy is always removed
    }

    [Fact]
    public async Task A_renamed_executable_is_not_stored_and_an_oversized_declared_body_gets_the_french_413_page()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"ed-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.Editeur);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/espace/notes-de-service/Create")).Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        // 1. An executable named .pdf: refused by the content check, nothing created.
        using var form = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" }, { new StringContent("Titre"), "Titre" } };
        form.Add(new ByteArrayContent(Encoding.Latin1.GetBytes("MZ\u0090\u0000 not a pdf")), "Fichier", "evil.pdf");
        await client.PostAsync("/espace/notes-de-service/Create", form);
        using (var scope = host.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Documents.AnyAsync(d => d.Titre == "Titre"));

        // 2. A declared length over the limit: 413 with a French page, the body is never read.
        using var big = new ByteArrayContent([1, 2, 3]);
        big.Headers.ContentLength = 200_000_000;
        big.Headers.ContentType = new("multipart/form-data");
        var response = await client.PostAsync("/espace/notes-de-service/Create", big);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Contains("Fichier trop volumineux", await response.Content.ReadAsStringAsync());
    }
}
