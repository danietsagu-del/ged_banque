using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The list of documents shows a page at a time (the database does the paging); the export carries every matching document.</summary>
public sealed class DocumentListPagingTests
{
    private const int Total = 250;

    private static async Task<(IsolatedHost Host, HttpClient Admin)> StartAsync()
    {
        var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");

        // 250 documents of the notes de service, published one minute apart (P-0001 is the most recent).
        await host.ScalarAsync<int>(
            "DECLARE @e uniqueidentifier = (SELECT TOP 1 Id FROM Employes), @d uniqueidentifier = (SELECT TOP 1 Id FROM Directions)," +
            " @t uniqueidentifier = (SELECT Id FROM TypesDocument WHERE CodeReference = N'NSE');" +
            " DECLARE @c uniqueidentifier = (SELECT TOP 1 Id FROM Categories WHERE TypeDocumentId = @t);" +
            " INSERT INTO Documents (Id, Reference, Titre, DatePublication, EstActif, EmployeId, DirectionId, CategorieId, TypeDocumentId, DateCreation, VisibleParTous)" +
            " SELECT NEWID(), N'P-' + RIGHT('0000' + CAST(n AS varchar(10)), 4), N'Document ' + CAST(n AS nvarchar(10)), DATEADD(MINUTE, -n, SYSDATETIME())," +
            $" 1, @e, @d, @c, @t, SYSDATETIME(), 1 FROM (SELECT TOP {Total} ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) x;" +
            " SELECT @@ROWCOUNT");

        var client = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(client, email, GedFixture.TestPassword)).StatusCode);
        return (host, client);
    }

    private static async Task<string> PageAsync(HttpClient client, string url) =>
        WebUtility.HtmlDecode(await (await client.GetAsync(url)).Content.ReadAsStringAsync());

    private static int Rows(string html) => Regex.Matches(html, "href=\"/espace/notes-de-service/Details/").Count;

    [Fact]
    public async Task The_list_shows_a_hundred_documents_a_page_and_the_pager_keeps_the_search()
    {
        var (host, admin) = await StartAsync();
        await using var _ = host;

        var first = await PageAsync(admin, "/espace/notes-de-service");
        Assert.Equal(100, Rows(first));
        Assert.Contains("250 document(s) — page 1 sur 3", first);
        Assert.Contains("P-0001", first);                    // the most recent first
        Assert.DoesNotContain("P-0101", first);
        Assert.DoesNotContain("Précédent", first);
        Assert.Contains("Suivant", first);

        var second = await PageAsync(admin, "/espace/notes-de-service?Page=2");
        Assert.Equal(100, Rows(second));
        Assert.Contains("page 2 sur 3", second);
        Assert.Contains("P-0101", second);
        Assert.DoesNotContain("P-0001", second);
        Assert.Contains("Précédent", second);

        var last = await PageAsync(admin, "/espace/notes-de-service?Page=3");
        Assert.Equal(50, Rows(last));
        Assert.DoesNotContain("Suivant", last);

        // A page out of range gives the nearest one.
        Assert.Contains("page 3 sur 3", await PageAsync(admin, "/espace/notes-de-service?Page=99"));
        Assert.Contains("page 1 sur 3", await PageAsync(admin, "/espace/notes-de-service?Page=-4"));

        // The criteria travel in the pager's links: the next page is the same search.
        var filtered = await PageAsync(admin, "/espace/notes-de-service?MotCle=Document");
        Assert.Matches("href=\"[^\"]*MotCle=Document[^\"]*Page=2|href=\"[^\"]*Page=2[^\"]*MotCle=Document", filtered);

        // A narrow search fits one page: no pager.
        var narrow = await PageAsync(admin, "/espace/notes-de-service?MotCle=P-0007");
        Assert.Equal(1, Rows(narrow));
        Assert.DoesNotContain("Suivant", narrow);
    }

    [Fact]
    public async Task The_export_carries_every_matching_document_not_only_the_first_page()
    {
        var (host, admin) = await StartAsync();
        await using var _ = host;

        var response = await admin.GetAsync("/espace/notes-de-service/ExporterExcel");
        var csv = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Total, csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1); // minus the header
        Assert.Contains("P-0250", csv);
        Assert.Contains("P-0001", csv);

        var some = await (await admin.GetAsync("/espace/notes-de-service/ExporterExcel?MotCle=P-002")).Content.ReadAsStringAsync();
        Assert.Equal(10, some.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1); // P-0020 to P-0029: the export applies the same filters
    }
}
