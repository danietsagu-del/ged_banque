using System.Net;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.2: a unique index that refuses a write nobody could check for (a concurrent save) becomes a French field error, not an error page.</summary>
public sealed class UniqueRaceTests
{
    /// <summary>Saves the same row from another connection just before this save, so that the unique index refuses it.</summary>
    private sealed class ConcurrentSave(Func<DbContext, Task<bool>> raceWith) : SaveChangesInterceptor
    {
        private int _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref _done) == 0 && await raceWith(eventData.Context!)) Interlocked.Exchange(ref _done, 1);
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static async Task<(IsolatedHost Host, HttpClient Client, string Token)> StartAsync(Func<IsolatedHost, Func<DbContext, Task<bool>>> race)
    {
        IsolatedHost? host = null;
        var interceptor = new ConcurrentSave(context => race(host!)(context));
        host = await IsolatedHost.CreateAsync(configureServices: services =>
            Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions.ConfigureDbContext<ApplicationDbContext>(services, o => o.AddInterceptors(interceptor)));
        var email = $"adm-{Guid.NewGuid():N}@africagoldenbank.com";
        await GedFixture.CreateUserAsync(host.Services, email, RoleNames.AdministrateurIT);
        var client = host.Factory.CreateAppClient();
        await GedFixture.LoginAsync(client, email, GedFixture.TestPassword);
        var html = await (await client.GetAsync("/Account/ChangePassword")).Content.ReadAsStringAsync();
        return (host, client, Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
    }

    [Fact]
    public async Task A_direction_code_saved_concurrently_gives_a_field_error_in_French()
    {
        var (host, client, token) = await StartAsync(h => async context =>
        {
            if (!context.ChangeTracker.Entries<Direction>().Any(e => e.State == EntityState.Added && e.Entity.Code == "RACE")) return false;
            await using var other = h.NewContext();
            other.Directions.Add(new Direction { Code = "RACE", Nom = "saved first" });
            await other.SaveChangesAsync();
            return true;
        });
        await using var _ = host;

        var response = await client.PostAsync("/Direction/Create", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["__RequestVerificationToken"] = token, ["Code"] = "RACE", ["Nom"] = "saved second" }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // the form again, not a 500
        Assert.Contains("Ce code de direction existe déjà.", System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
        await using var db = host.NewContext();
        Assert.Equal("saved first", (await db.Directions.AsNoTracking().SingleAsync(d => d.Code == "RACE")).Nom);
    }

    [Fact]
    public async Task A_category_saved_concurrently_gives_a_field_error_in_French()
    {
        Guid typeId = Guid.Empty;
        var (host, client, token) = await StartAsync(h => async context =>
        {
            if (!context.ChangeTracker.Entries<Categorie>().Any(e => e.State == EntityState.Added && e.Entity.Nom == "Race")) return false;
            await using var other = h.NewContext();
            other.Categories.Add(new Categorie { Nom = "Race", Description = "", TypeDocumentId = typeId });
            await other.SaveChangesAsync();
            return true;
        });
        await using var _ = host;
        await using (var db = host.NewContext()) typeId = (await db.TypesDocument.FirstAsync()).Id;

        var response = await client.PostAsync("/Categorie/Create", new FormUrlEncodedContent(new Dictionary<string, string>
            { ["__RequestVerificationToken"] = token, ["Nom"] = "Race", ["Description"] = "a description", ["TypeDocumentId"] = typeId.ToString() }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("Cette catégorie existe déjà pour ce type de document.", body);
        await using var check = host.NewContext();
        Assert.Equal(1, await check.Categories.CountAsync(c => c.Nom == "Race"));
    }
}
