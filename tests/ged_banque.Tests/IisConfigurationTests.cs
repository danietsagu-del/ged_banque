using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Plan item 3.7. IIS itself cannot run here, so the tests cover what can be proven without it: the published web.config,
/// the shutdown timeouts, the syntax of the two scripts, and the decision logic of the control script (its pure functions).
/// The control script itself must pass on staging.
/// </summary>
public sealed class IisConfigurationTests
{
    private static readonly string WebConfigPath = Path.Combine(RepositoryPaths.AppProject, "web.config");
    private static readonly string CheckScript = Path.Combine(RepositoryPaths.Root, "scripts", "iis", "check-iis.ps1");
    private static readonly string ConfigureScript = Path.Combine(RepositoryPaths.Root, "scripts", "iis", "configure-iis.ps1");

    private static async Task<string> PowerShellAsync(string command)
    {
        var start = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command }) start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var text = await output;
        Assert.True(process.ExitCode == 0, text + await error);
        return text.Trim();
    }

    private static XElement Section(string name) =>
        XDocument.Load(WebConfigPath).Descendants(name).Single();

    [Fact]
    public void The_published_web_config_hosts_in_process_with_the_planned_limits()
    {
        var asp = Section("aspNetCore");

        Assert.Equal("inprocess", asp.Attribute("hostingModel")!.Value);
        Assert.Equal("false", asp.Attribute("stdoutLogEnabled")!.Value);
        Assert.Equal("30", asp.Attribute("shutdownTimeLimit")!.Value);
        Assert.Equal("110000000", Section("requestLimits").Attribute("maxAllowedContentLength")!.Value);

        var error = Section("httpErrors").Elements("error").Single(e => e.Attribute("statusCode")!.Value == "404" && e.Attribute("subStatusCode")!.Value == "13");
        var target = error.Attribute("path")!.Value.TrimStart('/');
        Assert.True(File.Exists(Path.Combine(RepositoryPaths.AppProject, "wwwroot", target)), "the 404.13 page must exist in wwwroot");
        Assert.Equal("PassThrough", Section("httpErrors").Attribute("existingResponse")!.Value); // the application's own error pages stay
    }

    [Fact]
    public async Task The_application_stops_itself_before_IIS_stops_waiting()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;

        var shutdown = host.Services.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout;

        Assert.Equal(TimeSpan.FromSeconds(25), shutdown);
        Assert.True(shutdown < TimeSpan.FromSeconds(int.Parse(Section("aspNetCore").Attribute("shutdownTimeLimit")!.Value)));
    }

    [Theory]
    [MemberData(nameof(Scripts))]
    public async Task The_scripts_are_syntactically_valid_and_ASCII_only(string path)
    {
        var errors = await PowerShellAsync(
            $"$e = $null; [void][System.Management.Automation.Language.Parser]::ParseFile('{path}', [ref]$null, [ref]$e); $e.Count");

        Assert.Equal("0", errors);
        Assert.All(File.ReadAllBytes(path), b => Assert.True(b < 128, "PowerShell 5.1 reads BOM-less files as ANSI: keep the scripts ASCII"));
    }

    public static TheoryData<string> Scripts => new() { CheckScript, ConfigureScript };

    [Fact]
    public async Task The_control_script_decisions_are_right()
    {
        var json = await PowerShellAsync($@". '{CheckScript}'
$r = [ordered]@{{
  flagsWithQuery   = Test-LogFlags 'Date, Time, UriStem, UriQuery, HttpStatus'
  flagsWithout     = Test-LogFlags 'Date,Time,UriStem,HttpStatus'
  recycleOff       = Test-RecycleSchedule ([TimeSpan]::Zero) @()
  recycleNight     = Test-RecycleSchedule ([TimeSpan]::Zero) @([TimeSpan]'02:30:00', [TimeSpan]'23:00:00')
  recycleDaytime   = Test-RecycleSchedule ([TimeSpan]::Zero) @([TimeSpan]'13:00:00')
  recyclePeriodic  = Test-RecycleSchedule ([TimeSpan]'29:00:00') @()
  ntpDomain        = Test-NtpSource 'dc01.banque.local,0x8'
  ntpLocalClock    = Test-NtpSource 'Local CMOS Clock'
  ntpFreeRunning   = Test-NtpSource 'Free-running System Clock'
  offset           = Get-OffsetSeconds '09:12:01, +00.0012345s'
  offsetNegative   = Get-OffsetSeconds '09:12:01, -312.5000000s'
  offsetUnreadable = $null -eq (Get-OffsetSeconds 'error: no response')
}}
$r | ConvertTo-Json -Compress");
        var r = JsonDocument.Parse(json).RootElement;

        Assert.False(r.GetProperty("flagsWithQuery").GetBoolean());
        Assert.True(r.GetProperty("flagsWithout").GetBoolean());
        Assert.True(r.GetProperty("recycleOff").GetBoolean());
        Assert.True(r.GetProperty("recycleNight").GetBoolean());
        Assert.False(r.GetProperty("recycleDaytime").GetBoolean());
        Assert.False(r.GetProperty("recyclePeriodic").GetBoolean());
        Assert.True(r.GetProperty("ntpDomain").GetBoolean());
        Assert.False(r.GetProperty("ntpLocalClock").GetBoolean());
        Assert.False(r.GetProperty("ntpFreeRunning").GetBoolean());
        Assert.Equal(0.0012345, r.GetProperty("offset").GetDouble(), 6);
        Assert.Equal(312.5, r.GetProperty("offsetNegative").GetDouble(), 3); // the sign does not matter, only the size
        Assert.True(r.GetProperty("offsetUnreadable").GetBoolean());
    }

    [Fact]
    public async Task The_control_script_accepts_the_shipped_web_config_and_refuses_each_weakened_copy()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ged_iis_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string Variant(string name, string from, string to)
            {
                var path = Path.Combine(folder, name + ".config");
                File.WriteAllText(path, File.ReadAllText(WebConfigPath).Replace(from, to));
                Assert.NotEqual(File.ReadAllText(WebConfigPath), File.ReadAllText(path));
                return path;
            }

            var paths = new Dictionary<string, string>
            {
                ["shipped"] = WebConfigPath,
                ["outofprocess"] = Variant("outofprocess", "hostingModel=\"inprocess\"", "hostingModel=\"outofprocess\""),
                ["stdout"] = Variant("stdout", "stdoutLogEnabled=\"false\"", "stdoutLogEnabled=\"true\""),
                ["shutdown"] = Variant("shutdown", "shutdownTimeLimit=\"30\"", "shutdownTimeLimit=\"5\""),
                ["limit"] = Variant("limit", "maxAllowedContentLength=\"110000000\"", "maxAllowedContentLength=\"30000000\""),
                ["page"] = Variant("page", "subStatusCode=\"13\" path", "subStatusCode=\"14\" path"),
                ["missing"] = Path.Combine(folder, "absent.config")
            };

            var json = await PowerShellAsync($@". '{CheckScript}'
$out = [ordered]@{{}}
foreach ($pair in @({string.Join(",", paths.Select(p => $"@('{p.Key}','{p.Value}')"))})) {{
  $script:Findings.Clear()
  Get-WebConfigFindings -Path $pair[1]
  $out[$pair[0]] = @($script:Findings | Where-Object {{ -not $_.Pass }}).Count
}}
$out | ConvertTo-Json -Compress");
            var failures = JsonDocument.Parse(json).RootElement;

            Assert.Equal(0, failures.GetProperty("shipped").GetInt32());
            foreach (var weakened in new[] { "outofprocess", "stdout", "shutdown", "limit", "page", "missing" })
                Assert.True(failures.GetProperty(weakened).GetInt32() >= 1, $"'{weakened}' must be refused");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
