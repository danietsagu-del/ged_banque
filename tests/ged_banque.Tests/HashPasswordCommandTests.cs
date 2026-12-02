using ged_banque.Cli;
using ged_banque.Models;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace ged_banque.Tests;

/// <summary>--hash-password: the hash of the default password of the first user load, as a separate process like on the server.</summary>
public sealed class HashPasswordCommandTests
{
    private const string Good = "Defaut#Banque2026";

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(string? password)
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var environment = new Dictionary<string, string>();
        if (password is not null) environment[HashPasswordCommand.PasswordVariable] = password;
        return await AdminProcess.RunAsync(host, [HashPasswordCommand.Name], environment);
    }

    [Fact]
    public async Task It_prints_one_hash_the_application_accepts_and_never_the_password()
    {
        var (exit, output, error) = await RunAsync(Good);

        Assert.Equal(AdminExitCode.Success, exit);
        var hash = Assert.Single(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), l => l.StartsWith("AQAAAA"));
        Assert.True(hash.Length >= 60);
        var verdict = new PasswordHasher<ApplicationUser>().VerifyHashedPassword(new ApplicationUser(), hash, Good);
        Assert.Equal(PasswordVerificationResult.Success, verdict);
        Assert.DoesNotContain(Good, output + error);
    }

    [Fact]
    public async Task Without_the_variable_it_explains_what_to_do_and_prints_no_hash()
    {
        var (exit, output, error) = await RunAsync(null);

        Assert.Equal(AdminExitCode.Usage, exit);
        Assert.Contains(HashPasswordCommand.PasswordVariable, error);
        Assert.DoesNotContain("AQAAAA", output);
    }

    [Theory]
    [InlineData("Aa1!")]            // too short
    [InlineData("sansmajuscule1!")]
    [InlineData("SansChiffre!!")]
    [InlineData("SansSymbole123")]
    public async Task A_password_the_site_would_refuse_is_refused_and_not_hashed(string weak)
    {
        var (exit, output, error) = await RunAsync(weak);

        Assert.Equal(AdminExitCode.Failure, exit);
        Assert.DoesNotContain("AQAAAA", output);
        Assert.DoesNotContain(weak, output + error);
    }

    [Fact]
    public async Task The_leaked_administrator_password_cannot_become_the_default_password()
    {
        var (exit, output, _) = await RunAsync(LeakedCredentials.AdminPassword);

        Assert.Equal(AdminExitCode.Failure, exit);
        Assert.DoesNotContain("AQAAAA", output);
    }
}
