using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The next EMP-NNNN is the highest number in use plus one, computed by the database whatever the other matricules look like.</summary>
public sealed class MatriculeGeneratorTests
{
    private static async Task<string> NextAsync(IsolatedHost host)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IGenerateurMatricule>().GenererAsync();
    }

    private static async Task SetMatriculesAsync(IsolatedHost host, params string[] matricules)
    {
        foreach (var matricule in matricules)
        {
            await GedFixture.CreateUserAsync(host.Services, $"m-{Guid.NewGuid():N}@africagoldenbank.com", Models.Enums.RoleNames.AgentBancaire);
            await host.ScalarAsync<int>($"UPDATE TOP (1) Employes SET Matricule = N'{matricule}' WHERE Matricule LIKE N'TST-%'; SELECT @@ROWCOUNT");
        }
    }

    [Fact]
    public async Task The_first_matricule_is_EMP_0001_and_the_next_follows_the_highest()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        Assert.Equal("EMP-0001", await NextAsync(host));

        await SetMatriculesAsync(host, "EMP-0007", "EMP-0042", "BQ-00123");

        Assert.Equal("EMP-0043", await NextAsync(host));
    }

    [Fact]
    public async Task Values_that_are_not_numbers_or_far_too_large_count_for_nothing_and_a_huge_number_does_not_overflow()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;

        await SetMatriculesAsync(host, "EMP-abc", "EMP-99999999999999999999", "EMP-0005");
        Assert.Equal("EMP-0006", await NextAsync(host));

        await SetMatriculesAsync(host, "EMP-2147483647"); // the largest 32-bit number: +1 must not wrap to a negative number
        Assert.Equal("EMP-2147483648", await NextAsync(host));
    }
}
