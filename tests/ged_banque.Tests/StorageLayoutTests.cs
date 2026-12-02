using System.Diagnostics;
using System.Net;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 2.1a: the spaces must be real folders of the one share; a junction (or a DFS link) is refused, a missing share is not an error here.</summary>
public sealed class StorageLayoutTests
{
    // A junction needs no elevation (unlike a symbolic link on older Windows).
    private static void Junction(string link, string target)
    {
        Directory.CreateDirectory(target);
        var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "mklink /J failed");
    }

    [Fact]
    public void Real_folders_and_missing_ones_are_fine_a_redirected_space_is_reported_by_name()
    {
        var root = Path.Combine(Path.GetTempPath(), "ged_layout_" + Guid.NewGuid().ToString("N"));
        var elsewhere = Path.Combine(Path.GetTempPath(), "ged_layout_target_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "document"));
            Assert.Empty(StorageLayoutCheck.Violations(root));                         // real folder + others not created yet
            Assert.Empty(StorageLayoutCheck.Violations(root + "_does_not_exist"));     // unreachable share: not this check's business

            Junction(Path.Combine(root, "archive"), elsewhere);
            Assert.Equal(["archive"], StorageLayoutCheck.Violations(root));
        }
        finally
        {
            if (Directory.Exists(Path.Combine(root, "archive"))) Directory.Delete(Path.Combine(root, "archive")); // removes the junction only
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(elsewhere)) Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Fact]
    public async Task A_redirected_space_makes_the_host_not_ready_by_name()
    {
        var elsewhere = Path.Combine(Path.GetTempPath(), "ged_layout_target_" + Guid.NewGuid().ToString("N"));
        await using var host = await IsolatedHost.CreateAsync();
        Junction(Path.Combine(host.Root, "temporaire"), elsewhere);
        try
        {
            var response = await host.Factory.CreateAppClient().GetAsync("/sante/pret");

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Contains("emplacements", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            Directory.Delete(Path.Combine(host.Root, "temporaire")); // the junction, not its target
            if (Directory.Exists(elsewhere)) Directory.Delete(elsewhere, recursive: true);
        }
    }
}
