using System.Diagnostics;

namespace ged_banque.Tests.Infrastructure;

/// <summary>Runs the REAL application program (a separate process) with an emergency command, against a given database.</summary>
public static class AdminProcess
{
    /// <summary>The application output folder that matches the configuration of the test run (Debug or Release).</summary>
    public static string AppOutput
    {
        get
        {
            var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
            var path = Path.Combine(RepositoryPaths.AppProject, "bin", configuration, "net10.0");
            return File.Exists(Path.Combine(path, "ged_banque.dll"))
                ? path
                : throw new FileNotFoundException("Application output not found: " + path);
        }
    }

    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        IsolatedHost host, IEnumerable<string> arguments, IDictionary<string, string>? extraEnvironment = null)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = AppOutput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        start.ArgumentList.Add(Path.Combine(AppOutput, "ged_banque.dll"));
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        // Explicit environment, as the scheduled task does: nothing here comes from the developer's machine (see the e-mail keys below).
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["DOTNET_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__DefaultConnection"] = TestDatabase.ConnectionString(host.Database);
        start.Environment["DataProtection__KeysPath"] = host.KeysFolder; // the SAME key ring as the site
        start.Environment["Email__PublicBaseUrl"] = "https://ged.test";
        // Development also reads the developer's user secrets (a real SMTP relay and its password may be stored there for a manual
        // test): environment variables win over them, so every sending key is pinned here. A test that sends overrides them below.
        start.Environment["Email__Actif"] = "false";
        start.Environment["Email__Hote"] = "";
        start.Environment["Email__Port"] = "25";
        start.Environment["Email__Ssl"] = "false";
        start.Environment["Email__Utilisateur"] = "";
        start.Environment["Email__MotDePasse"] = "";
        start.Environment["Email__Expediteur"] = "ged@banque.cm";
        // The same for the keys that decide who is warned, which domains are accepted and WHERE the files are: the storage is the one of
        // the isolated host (never the shared development folder) and nobody receives an alert unless a test asks for it.
        start.Environment["Security__AlertEmail"] = "";
        start.Environment["Account__AllowedEmailDomains__0"] = "africagoldenbank.com";
        start.Environment["StockageFichiers__CheminRacine"] = host.Root;
        start.Environment["Security__AdminMfaRequired"] = "false";
        start.Environment["Security__HumanResourcesMfaRequired"] = "false";
        start.Environment["Seed__AdminDirectionCode"] = "AUD";
        start.Environment["Seed__ReferenceData"] = "true";
        start.Environment["Audit__MirrorFolder"] = Path.Combine(host.Root, "audit-copy");
        start.Environment["Journalisation__Dossier"] = Path.Combine(host.Root, "logs");
        foreach (var (key, value) in extraEnvironment ?? new Dictionary<string, string>())
            start.Environment[key] = value;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // A command that does not finish must not stay behind as an orphan process holding the database and the log files.
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The command '{string.Join(' ', arguments)}' did not finish within 2 minutes and was stopped.");
        }

        return (process.ExitCode, await output, await error);
    }
}
