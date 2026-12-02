using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan items 1.5 and 2.1: numbers are unique under concurrency, and a failed creation leaves no hole, no file and no phantom row.</summary>
public sealed class ReferenceNumberingTests
{
    private sealed class FailFirstDocumentSave : SaveChangesInterceptor
    {
        private int _failed;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var inserting = eventData.Context!.ChangeTracker.Entries<ged_banque.Models.Document>().Any(e => e.State == EntityState.Added);
            if (inserting && Interlocked.Exchange(ref _failed, 1) == 0) throw new DbUpdateException("simulated failure of the document insert");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Twenty_parallel_generations_give_twenty_distinct_consecutive_references()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        Guid typeId;
        await using (var db = host.NewContext()) typeId = (await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE")).Id;

        var references = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            using var scope = host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IGenerateurReferenceDocument>().GenererAsync(typeId);
        }));

        Assert.Equal(20, references.Distinct().Count());
        var numbers = references.Select(r => int.Parse(r[4..])).OrderBy(n => n).ToList();
        Assert.Equal(numbers[0] + 19, numbers[^1]); // consecutive: no number skipped
    }

    [Fact]
    public async Task A_creation_whose_insert_fails_removes_its_file_leaves_no_row_and_does_not_burn_a_number()
    {
        var once = new FailFirstDocumentSave(); // ONE instance: every request builds its own context, but only the first insert may fail
        await using var host = await IsolatedHost.CreateAsync(configureServices: services =>
            services.ConfigureDbContext<ApplicationDbContext>(options => options.AddInterceptors(once)));
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var page = await (await client.GetAsync("/Documents/Create")).Content.ReadAsStringAsync();
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

        Guid typeId, directionId, categoryId;
        await using (var db = host.NewContext())
        {
            var type = await db.TypesDocument.FirstAsync(t => t.CodeReference == "NSE");
            typeId = type.Id;
            directionId = (await db.Directions.FirstAsync()).Id;
            categoryId = (await db.Categories.FirstAsync(c => c.TypeDocumentId == typeId)).Id;
        }

        Task<HttpResponseMessage> Create(string title)
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(token), "__RequestVerificationToken" }, { new StringContent(title), "Titre" },
                { new StringContent(directionId.ToString()), "DirectionId" }, { new StringContent(categoryId.ToString()), "CategorieId" },
                { new StringContent(typeId.ToString()), "TypeDocumentId" }, { new StringContent("true"), "VisibleParTous" }
            };
            var file = new ByteArrayContent("%PDF-1.4 new document"u8.ToArray());
            file.Headers.ContentType = new("application/pdf");
            form.Add(file, "Fichier", "doc.pdf");
            return client.PostAsync("/Documents/Create", form);
        }

        var failed = await Create("first, refused by the database");
        Assert.NotEqual(HttpStatusCode.Redirect, failed.StatusCode); // not a success

        await using (var db = host.NewContext())
        {
            Assert.Equal(0, await db.Documents.CountAsync());
            Assert.Equal(0, (await db.TypesDocument.AsNoTracking().SingleAsync(t => t.Id == typeId)).DernierNumero); // the counter was rolled back
            Assert.True(await db.AuditLogs.AnyAsync(a => a.TypeAction == TypeActionAudit.CreationDocument && a.Resultat == ResultatAudit.Echec && a.DocumentId == null));
        }
        var documentFolder = Path.Combine(host.Root, "document");
        Assert.True(!Directory.Exists(documentFolder) || Directory.GetFiles(documentFolder, "*", SearchOption.AllDirectories).Length == 0, "the copied file must be removed");

        // The next creation succeeds and takes number 1: no hole.
        var second = await Create("second");
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        await using var final = host.NewContext();
        Assert.EndsWith("-0001", (await final.Documents.AsNoTracking().SingleAsync()).Reference);
    }
}
