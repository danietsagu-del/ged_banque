using System.Globalization;
using System.Net;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// The application shows dates and numbers the French way whatever the regional settings of the machine: Program fixes the culture
/// of the whole process to fr-FR (AppCulture) before the web site or an emergency command starts.
/// </summary>
public sealed class AppCultureTests
{
    [Fact]
    public async Task The_site_shows_numbers_in_french_whatever_the_culture_of_the_machine()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;

        // The culture is the process default, so it also reaches the background services and every request.
        Assert.Equal("fr-FR", CultureInfo.DefaultThreadCurrentCulture?.Name);
        Assert.Equal("fr-FR", CultureInfo.DefaultThreadCurrentUICulture?.Name);

        // A version of 1 536 bytes: its direction weighs "1,5 Ko" on the dashboard (an en-US or en-CA machine would show "1.5 Ko").
        var (documentId, _, _) = await PublishedDocuments.CreateAsync(host, "Taille");
        await using (var db = host.NewContext())
        {
            await db.Versions.Where(v => v.DocumentId == documentId).ExecuteUpdateAsync(s => s.SetProperty(v => v.SizeBytes, 1536L));
        }

        var email = $"admin-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT, "AUD");
        var admin = host.Factory.CreateAppClient();
        Assert.Equal(HttpStatusCode.Redirect, (await GedFixture.LoginAsync(admin, email, GedFixture.TestPassword)).StatusCode);

        var page = WebUtility.HtmlDecode(await (await admin.GetAsync("/Supervision")).Content.ReadAsStringAsync());
        Assert.Contains("1,5 Ko", page);
    }
}
