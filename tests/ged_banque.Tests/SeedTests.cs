using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 0.3: the seed is idempotent and only fills empty tables.</summary>
[Collection(GedCollection.Name)]
public sealed class SeedTests(GedFixture fixture) : IAsyncLifetime
{
    // Every test starts from a freshly seeded database.
    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<bool> RunSeedAsync()
    {
        using var scope = fixture.Services.CreateScope();
        return await DbInitializer.InitialiserAsync(scope.ServiceProvider);
    }

    private async Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = fixture.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private Task<string> SnapshotAsync() => QueryAsync(async db =>
    {
        var directions = await db.Directions.OrderBy(d => d.Code).Select(d => $"{d.Id}|{d.Code}|{d.Nom}").ToListAsync();
        var types = await db.TypesDocument.OrderBy(t => t.CodeReference)
            .Select(t => $"{t.Id}|{t.CodeReference}|{t.Nom}|{t.Slug}|{t.Description}|{t.EstEspaceDedie}|{t.LibellePluriel}|{t.LibelleCreation}|{t.Icone}|{t.DernierNumero}")
            .ToListAsync();
        var categories = await db.Categories.OrderBy(c => c.Id).Select(c => $"{c.Id}|{c.Nom}|{c.TypeDocumentId}").ToListAsync();
        var users = await db.Users.OrderBy(u => u.Id).Select(u => $"{u.Id}|{u.Email}").ToListAsync();
        var employees = await db.Employes.OrderBy(e => e.Id).Select(e => $"{e.Id}|{e.Matricule}|{e.UtilisateurId}").ToListAsync();
        var roles = await db.Roles.OrderBy(r => r.Name).Select(r => r.Name).ToListAsync();
        return string.Join("\n", directions.Concat(types).Concat(categories).Concat(users).Concat(employees).Concat(roles!));
    });

    [Fact]
    public async Task A_fresh_database_gets_the_expected_reference_data()
    {
        var (directions, types, categories, roles) = await QueryAsync(async db => (
            await db.Directions.CountAsync(),
            await db.TypesDocument.OrderBy(t => t.CodeReference).ToListAsync(),
            await db.Categories.CountAsync(),
            await db.Roles.Select(r => r.Name).ToListAsync()));

        Assert.Equal(12, directions);
        Assert.Equal(10, categories);
        Assert.Equal(4, roles.Count);
        Assert.Contains(RoleNames.HumanResources, roles);

        Assert.Collection(types,
            nse =>
            {
                Assert.Equal("NSE", nse.CodeReference);
                Assert.Equal("notes-de-service", nse.Slug);
                Assert.True(nse.EstEspaceDedie);
                Assert.True(nse.ManagedByHumanResources);
            },
            pro =>
            {
                Assert.Equal("PRO", pro.CodeReference);
                Assert.Equal("procedures", pro.Slug);
                Assert.True(pro.EstEspaceDedie);
                Assert.True(pro.ManagedByHumanResources);
            });

        var adminHasEmploye = await QueryAsync(db => db.Employes.AnyAsync(e => e.Matricule == "ADM-0001"));
        Assert.True(adminHasEmploye);
    }

    [Fact]
    public async Task Running_the_seed_twice_changes_nothing()
    {
        var before = await SnapshotAsync();

        Assert.True(await RunSeedAsync());
        Assert.True(await RunSeedAsync());

        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact]
    public async Task A_deleted_direction_is_not_recreated_at_the_next_start()
    {
        await QueryAsyncAndSave(async db =>
            db.Directions.Remove(await db.Directions.SingleAsync(d => d.Code == "JUR")));

        await RunSeedAsync();

        Assert.False(await QueryAsync(db => db.Directions.AnyAsync(d => d.Code == "JUR")));
        Assert.Equal(11, await QueryAsync(db => db.Directions.CountAsync()));
    }

    [Fact]
    public async Task A_deleted_category_is_not_recreated_at_the_next_start()
    {
        await QueryAsyncAndSave(async db =>
            db.Categories.Remove(await db.Categories.FirstAsync(c => c.Nom == "Démission")));

        await RunSeedAsync();

        Assert.False(await QueryAsync(db => db.Categories.AnyAsync(c => c.Nom == "Démission")));
        Assert.Equal(9, await QueryAsync(db => db.Categories.CountAsync()));
    }

    [Fact]
    public async Task An_existing_document_type_is_never_modified_by_the_seed()
    {
        await QueryAsyncAndSave(async db =>
        {
            var type = await db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE");
            type.Description = "Description modifiée par un administrateur";
            type.LibellePluriel = "Communications";
            type.Icone = "bi-megaphone";
        });

        await RunSeedAsync();

        var type = await QueryAsync(db => db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE"));
        Assert.Equal("Description modifiée par un administrateur", type.Description);
        Assert.Equal("Communications", type.LibellePluriel);
        Assert.Equal("bi-megaphone", type.Icone);
    }

    [Fact]
    public async Task A_seeded_type_the_administrator_gave_another_code_is_not_created_again_and_the_site_stays_ready()
    {
        // The administrator changes the code of the notes de service (allowed while no document uses it).
        await QueryAsyncAndSave(async db => (await db.TypesDocument.SingleAsync(t => t.CodeReference == "NSE")).CodeReference = "NS");
        try
        {
            // Before the fix the seed saw no "NSE", added a second "Note de service" and the unique indexes on Nom and Slug
            // refused it: the start-up failed and the site answered 503.
            Assert.True(await RunSeedAsync());

            var types = await QueryAsync(db => db.TypesDocument.AsNoTracking().OrderBy(t => t.Slug).ToListAsync());
            Assert.Equal(["notes-de-service", "procedures"], types.Select(t => t.Slug));
            Assert.Equal("NS", types.Single(t => t.Slug == "notes-de-service").CodeReference);
        }
        finally
        {
            await QueryAsyncAndSave(async db => (await db.TypesDocument.SingleAsync(t => t.Slug == "notes-de-service")).CodeReference = "NSE");
        }
    }

    private async Task QueryAsyncAndSave(Func<ApplicationDbContext, Task> change)
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await change(db);
        await db.SaveChangesAsync();
    }
}
