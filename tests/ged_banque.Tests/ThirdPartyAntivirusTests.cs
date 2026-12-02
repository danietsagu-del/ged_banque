using ged_banque.Options;
using ged_banque.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.11, third-party antivirus (the bank runs Kaspersky): real-time protection and command-line engines, and the startup proof.</summary>
public sealed class ThirdPartyAntivirusTests
{
    private static OnAccessAntivirusScanner OnAccess(Exception? failure) =>
        new(NullLogger<OnAccessAntivirusScanner>.Instance, (_, _) => failure is null ? Task.CompletedTask : throw failure);

    [Theory]
    [InlineData(0x800700E1, ScanVerdict.Threat)]      // 225: the file contains a virus
    [InlineData(0x800700E2, ScanVerdict.Threat)]      // 226: the file contained a virus and was deleted
    [InlineData(0x80070020, ScanVerdict.Unavailable)] // 32: sharing violation: not an antivirus verdict, the upload is refused anyway
    public async Task A_blocked_read_is_a_threat_and_any_other_failure_refuses_the_upload(uint hresult, ScanVerdict expected) =>
        Assert.Equal(expected, await OnAccess(new IOException("blocked", unchecked((int)hresult))).ScanAsync("x"));

    [Fact]
    public async Task Access_denied_or_a_vanished_file_means_the_antivirus_took_it_and_a_clean_read_is_clean()
    {
        Assert.Equal(ScanVerdict.Threat, await OnAccess(new UnauthorizedAccessException()).ScanAsync("x"));
        Assert.Equal(ScanVerdict.Threat, await OnAccess(new FileNotFoundException()).ScanAsync("x"));
        Assert.Equal(ScanVerdict.Clean, await OnAccess(null).ScanAsync("x"));
    }

    [Fact]
    public async Task The_scanner_really_reads_the_whole_file_when_nothing_blocks_it()
    {
        var path = Path.Combine(Path.GetTempPath(), "ged_av_" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, "harmless content");
        try
        {
            Assert.Equal(ScanVerdict.Clean, await new OnAccessAntivirusScanner(NullLogger<OnAccessAntivirusScanner>.Instance).ScanAsync(path));
            Assert.Equal(ScanVerdict.Threat, await new OnAccessAntivirusScanner(NullLogger<OnAccessAntivirusScanner>.Instance).ScanAsync(path + ".gone"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static CommandLineAntivirusScanner CommandLine(string arguments, int[] threat, int[]? clean = null, string? executable = null) =>
        new(Microsoft.Extensions.Options.Options.Create(new AntivirusOptions
        {
            Enabled = true, Engine = AntivirusEngine.CommandLine,
            ScannerExecutable = executable ?? Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            ScannerArguments = arguments.Split(' '), ThreatExitCodes = threat, CleanExitCodes = clean ?? [0]
        }), NullLogger<CommandLineAntivirusScanner>.Instance);

    [Fact]
    public async Task The_command_line_engine_maps_exit_codes_and_substitutes_the_file()
    {
        Assert.Equal(ScanVerdict.Clean, await CommandLine("/c exit 0", [7]).ScanAsync("x"));
        Assert.Equal(ScanVerdict.Threat, await CommandLine("/c exit 7", [7]).ScanAsync("x"));
        Assert.Equal(ScanVerdict.Unavailable, await CommandLine("/c exit 9", [7]).ScanAsync("x"));      // unknown code: refused
        Assert.Equal(ScanVerdict.Threat, await CommandLine("/c exit 7", [7], clean: [7]).ScanAsync("x")); // a threat code wins over a clean one
        Assert.Equal(ScanVerdict.Unavailable, await CommandLine("/c exit 0", [7], executable: @"C:\does\not\exist.exe").ScanAsync("x"));

        // {file} is replaced by the real path: "if exist {file}" is true only when the file is passed.
        var path = Path.Combine(Path.GetTempPath(), "ged_av_" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(path, "x");
        try { Assert.Equal(ScanVerdict.Threat, await CommandLine("/c if exist {file} (exit 7) else (exit 0)", [7]).ScanAsync(path)); }
        finally { File.Delete(path); }
    }

    private sealed class FixedScanner(ScanVerdict verdict) : IAntivirusScanner
    {
        public bool IsEnabled => true;

        public Task<ScanVerdict> ScanAsync(string localPath, CancellationToken cancellationToken = default) => Task.FromResult(verdict);
    }

    [Fact]
    public async Task The_startup_self_test_passes_only_when_the_antivirus_blocks_the_test_file_and_cleans_up()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ged_selftest_" + Guid.NewGuid().ToString("N"));
        try
        {
            await AntivirusSelfTest.RunAsync(new FixedScanner(ScanVerdict.Threat), NullLogger.Instance, folder, testContent: "harmless");

            var notBlocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AntivirusSelfTest.RunAsync(new FixedScanner(ScanVerdict.Clean), NullLogger.Instance, folder, testContent: "harmless"));
            Assert.Contains("NOT blocked", notBlocked.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                AntivirusSelfTest.RunAsync(new FixedScanner(ScanVerdict.Unavailable), NullLogger.Instance, folder, testContent: "harmless"));

            Assert.Empty(Directory.GetFiles(folder)); // the test file never stays behind
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_embedded_test_string_is_the_standard_EICAR_signature_but_is_not_written_in_one_piece_in_the_source()
    {
        Assert.Equal(68, AntivirusSelfTest.Eicar().Length);
        Assert.StartsWith("X5O!P%@AP[4\\PZX54(P^)7CC)7}$EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*", AntivirusSelfTest.Eicar());
    }
}
