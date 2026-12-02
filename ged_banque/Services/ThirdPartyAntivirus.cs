using System.Diagnostics;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>What a real-time antivirus does to a file it refuses: Windows reports it as an I/O error with one of two HRESULTs.</summary>
public static class AntivirusInfection
{
    /// <summary>ERROR_VIRUS_INFECTED (225): the operation did not complete because the file contains a virus.</summary>
    public const int VirusInfected = unchecked((int)0x800700E1);

    /// <summary>ERROR_VIRUS_DELETED (226): the file contained a virus and was deleted.</summary>
    public const int VirusDeleted = unchecked((int)0x800700E2);

    public static bool IsInfection(Exception exception) =>
        exception is IOException io && (io.HResult == VirusInfected || io.HResult == VirusDeleted);
}

/// <summary>
/// For a third-party antivirus with real-time protection (Kaspersky, for example): the file is written to a LOCAL folder
/// the antivirus watches, then READ back in full. The antivirus scans on open and read and, for an infected file, makes the
/// operation fail (HRESULT 225 or 226), deny access or remove the file: all of that is a threat. Any other failure is
/// "unavailable" and the upload is refused. It only works if the antivirus is really active on the folder: the application proves
/// it at startup with the standard EICAR test file (<see cref="AntivirusSelfTest"/>) and refuses to start otherwise.
/// The antivirus policy must NOT exclude the folder used for scanning (the temporary folder of the pool).
/// </summary>
public sealed class OnAccessAntivirusScanner(
    ILogger<OnAccessAntivirusScanner> logger, Func<string, CancellationToken, Task>? reader = null, AntivirusHealth? health = null) : IAntivirusScanner
{
    private static readonly SemaphoreSlim Slots = new(2);

    public bool IsEnabled => true;

    public async Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default)
    {
        // The periodic self-test saw the protection off: reading the file back proves nothing, the upload is refused.
        if (health?.IsFailed == true) return ScanVerdict.Unavailable;

        await Slots.WaitAsync(cancellationToken);
        try
        {
            await (reader ?? ReadFullyAsync)(localPath, cancellationToken);
            return ScanVerdict.Clean;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The antivirus refused the read, denied access, or took the file away: a file the application itself wrote a moment ago
            // does not vanish or become unreadable for any other reason.
            if (AntivirusInfection.IsInfection(ex) || ex is UnauthorizedAccessException or FileNotFoundException)
            {
                logger.LogWarning("The real-time antivirus blocked a file ({Kind}).", ex.GetType().Name);
                return ScanVerdict.Threat;
            }

            logger.LogError(ex, "The file could not be read back for the antivirus check.");
            return ScanVerdict.Unavailable;
        }
        finally
        {
            Slots.Release();
        }
    }

    private static async Task ReadFullyAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var buffer = new byte[81920];
        while (await stream.ReadAsync(buffer, cancellationToken) > 0)
        {
            // Reading is the point: the real-time protection decides while the bytes are read.
        }
    }
}

/// <summary>
/// An antivirus with a command line (the bank's Kaspersky administrator supplies the command and its exit codes: nothing is guessed
/// here). <c>Antivirus:ScannerArguments</c> holds the arguments, <c>{file}</c> is replaced by the path. An exit code listed in
/// <c>CleanExitCodes</c> is clean, one in <c>ThreatExitCodes</c> is a threat, anything else refuses the upload.
/// </summary>
public sealed class CommandLineAntivirusScanner(IOptions<AntivirusOptions> options, ILogger<CommandLineAntivirusScanner> logger) : IAntivirusScanner
{
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public bool IsEnabled => true;

    public async Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default)
    {
        var settings = options.Value;
        if (!File.Exists(settings.ScannerExecutable))
        {
            logger.LogError("Antivirus executable not found: {Executable}.", settings.ScannerExecutable);
            return ScanVerdict.Unavailable;
        }

        await Slots.WaitAsync(cancellationToken);
        try
        {
            var start = new ProcessStartInfo(settings.ScannerExecutable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var argument in settings.ScannerArguments) start.ArgumentList.Add(argument.Replace("{file}", localPath, StringComparison.Ordinal));

            using var process = Process.Start(start);
            if (process is null) return ScanVerdict.Unavailable;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                logger.LogError("The antivirus scan timed out.");
                return ScanVerdict.Unavailable;
            }

            return Verdict(process.ExitCode, settings);
        }
        finally
        {
            Slots.Release();
        }
    }

    /// <summary>A code listed as a threat wins over one listed as clean; an unknown code is never "probably fine".</summary>
    public static ScanVerdict Verdict(int exitCode, AntivirusOptions settings) =>
        settings.ThreatExitCodes.Contains(exitCode) ? ScanVerdict.Threat
        : settings.CleanExitCodes.Contains(exitCode) ? ScanVerdict.Clean
        : ScanVerdict.Unavailable;
}

/// <summary>
/// Startup proof that the real-time antivirus is active on the scanning folder: the standard EICAR test file is written and read
/// back, and it MUST be blocked. If it is not, the application refuses to start (a "protected" site with no antivirus is worse
/// than a site that is down). EICAR is harmless by design; the bank's security team is told to expect one alert per start.
/// </summary>
public static class AntivirusSelfTest
{
    // The standard 68-character EICAR test string, built at run time so that the source file and the assembly are not themselves flagged.
    internal static string Eicar() => "X5O!P%@AP[4" + "\\PZX54(P^)7CC)7}" + "$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";

    /// <param name="testContent">The content to write; the standard EICAR string unless a test supplies a harmless one.</param>
    public static async Task RunAsync(IAntivirusScanner scanner, ILogger logger, string folder, CancellationToken cancellationToken = default, string? testContent = null)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "ged_selftest_" + Guid.NewGuid().ToString("N") + ".txt");
        ScanVerdict verdict;
        try
        {
            try
            {
                await File.WriteAllTextAsync(path, testContent ?? Eicar(), cancellationToken);
            }
            catch (Exception ex) when (AntivirusInfection.IsInfection(ex) || ex is UnauthorizedAccessException)
            {
                logger.LogInformation("Antivirus self-test passed: the test file was blocked when written.");
                return;
            }

            verdict = await scanner.ScanAsync(path, cancellationToken);
        }
        finally
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (verdict != ScanVerdict.Threat)
            throw new InvalidOperationException(
                "Antivirus self-test failed: the EICAR test file was NOT blocked in '" + folder + "'. The real-time protection is not active on this folder " +
                "(or the folder is excluded by the antivirus policy). The application refuses to start without a working antivirus.");

        logger.LogInformation("Antivirus self-test passed: the EICAR test file was blocked.");
    }
}
