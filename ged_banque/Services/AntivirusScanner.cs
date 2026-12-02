using System.Diagnostics;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

public enum ScanVerdict
{
    Clean,
    Threat,

    /// <summary>The scan could not run or gave no clear answer: the file is REFUSED (never "probably fine").</summary>
    Unavailable
}

public interface IAntivirusScanner
{
    bool IsEnabled { get; }

    /// <summary>Scans a LOCAL file (copied to a local folder first: never a file on the share).</summary>
    Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default);
}

/// <summary>Antivirus switched off (Development): every file is reported clean.</summary>
public sealed class DisabledAntivirusScanner : IAntivirusScanner
{
    public bool IsEnabled => false;

    public Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default) => Task.FromResult(ScanVerdict.Clean);
}

/// <summary>
/// Microsoft Defender through MpCmdRun: exit code 0 = clean, 2 = threat, anything else = refused. At most two scans
/// at a time, 60 seconds each. <c>-DisableRemediation</c> keeps Defender from deleting the file and from writing an event:
/// the application records the threat itself.
/// </summary>
public sealed class DefenderAntivirusScanner(IOptions<AntivirusOptions> options, ILogger<DefenderAntivirusScanner> logger) : IAntivirusScanner
{
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    public bool IsEnabled => true;

    public async Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default)
    {
        string executable = options.Value.ScannerExecutable;
        if (!File.Exists(executable))
        {
            logger.LogError("Antivirus executable not found: {Executable}.", executable);
            return ScanVerdict.Unavailable;
        }

        await Slots.WaitAsync(cancellationToken);
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (var argument in new[] { "-Scan", "-ScanType", "3", "-File", localPath, "-DisableRemediation" })
                start.ArgumentList.Add(argument);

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

            return process.ExitCode switch { 0 => ScanVerdict.Clean, 2 => ScanVerdict.Threat, _ => ScanVerdict.Unavailable };
        }
        finally
        {
            Slots.Release();
        }
    }
}
