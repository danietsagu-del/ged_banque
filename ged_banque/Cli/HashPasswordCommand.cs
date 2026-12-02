using ged_banque.Models;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Cli;

/// <summary>
/// <c>--hash-password</c> turns the default password of the first user load into the hash that
/// <c>scripts/load-users.sql</c> stores. The password comes from the environment variable <see cref="PasswordVariable"/>
/// (never from the command line, a file or the repository), is judged by the SAME rules as any password of the site (length,
/// complexity, leaked-password list) and is never printed: the only output is the hash, on one line.
/// </summary>
public static class HashPasswordCommand
{
    public const string Name = "--hash-password";
    public const string PasswordVariable = "GED_DEFAULT_PASSWORD";

    public static async Task<int> RunAsync(IServiceProvider services, TextWriter output, TextWriter error)
    {
        var password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            await error.WriteLineAsync($"La variable d'environnement {PasswordVariable} doit contenir le mot de passe par défaut.");
            return AdminExitCode.Usage;
        }

        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var probe = new ApplicationUser { UserName = "initial-load", Email = "initial-load@invalid.local" };

        // The validators of the site judge the password (the descriptions never repeat it).
        var refusals = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var verdict = await validator.ValidateAsync(users, probe, password);
            if (!verdict.Succeeded) refusals.AddRange(verdict.Errors.Select(e => e.Description));
        }

        if (refusals.Count > 0)
        {
            await error.WriteLineAsync("Mot de passe refusé par la politique de l'application :");
            foreach (var refusal in refusals.Distinct()) await error.WriteLineAsync($"- {refusal}");
            return AdminExitCode.Failure;
        }

        await output.WriteLineAsync(users.PasswordHasher.HashPassword(probe, password));
        return AdminExitCode.Success;
    }
}
