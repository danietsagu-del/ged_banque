using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Checks the test infrastructure itself: snapshot isolation, reset and re-seed.</summary>
[Collection(GedCollection.Name)]
public sealed class FixtureTests(GedFixture fixture)
{
    [Fact]
    public async Task Test_database_runs_with_read_committed_snapshot()
    {
        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var enabled = await db.Database
            .SqlQueryRaw<int>("SELECT CAST(is_read_committed_snapshot_on AS int) AS [Value] FROM sys.databases WHERE name = DB_NAME()")
            .SingleAsync();

        Assert.Equal(1, enabled);
    }

    [Fact]
    public async Task Reset_removes_test_data_and_runs_the_seed_again()
    {
        var email = $"reset-{Guid.NewGuid():N}@africagoldenbank.com";
        await fixture.CreateUserAsync(email, RoleNames.AgentBancaire);

        await fixture.ResetAsync();

        using var scope = fixture.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.Email == email));
        Assert.True(await db.Directions.AnyAsync(d => d.Code == "AUD"));
        Assert.True(await db.Roles.AnyAsync(r => r.Name == RoleNames.AdministrateurIT));
        Assert.True(await db.Users.AnyAsync(), "the seed admin must exist again after the reset");
    }
}
