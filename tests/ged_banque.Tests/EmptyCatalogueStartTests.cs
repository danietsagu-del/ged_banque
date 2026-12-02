using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>A production start (no example data): the administrator's own direction only, then the administrator builds the catalogue.</summary>
public sealed class EmptyCatalogueStartTests
{
    private static readonly Dictionary<string, string> Settings = new()
    {
        ["Seed:ReferenceData"] = "false",
        ["Seed:AdminEmail"] = "premier.admin@africagoldenbank.com",
        ["Seed:AdminDirectionCode"] = "dg",
        ["Seed:AdminDirectionName"] = "Direction Générale",
        ["Account:AllowedEmailDomains:0"] = "africagoldenbank.com"
    };

    [Fact]
    public async Task Without_example_data_only_the_direction_of_the_first_administrator_exists()
    {
        await using var host = await IsolatedHost.CreateAsync(Settings);
        _ = host.Factory.Server;

        Assert.Equal(1, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Directions"));
        Assert.Equal("DG", await host.ScalarAsync<string>("SELECT Code FROM Directions"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM TypesDocument"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Categories"));

        // The administrator exists, attached to that direction.
        Assert.Equal(1, await host.ScalarAsync<int>(
            "SELECT COUNT(*) FROM Employes e JOIN Directions d ON d.Id = e.DirectionId JOIN AspNetUsers u ON u.Id = e.UtilisateurId " +
            "WHERE d.Code = 'DG' AND u.Email = 'premier.admin@africagoldenbank.com'"));
    }

    [Fact]
    public async Task With_example_data_the_twelve_directions_the_two_types_and_their_categories_are_seeded_as_before()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Seed:ReferenceData"] = "true" });
        _ = host.Factory.Server;

        Assert.Equal(12, await host.ScalarAsync<int>("SELECT COUNT(*) FROM Directions"));
        Assert.Equal(2, await host.ScalarAsync<int>("SELECT COUNT(*) FROM TypesDocument"));
        Assert.True(await host.ScalarAsync<int>("SELECT COUNT(*) FROM Categories") >= 10);
    }
}
