using ged_banque.Infrastructure;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using System.Reflection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.5: the share is measured by a background job at night, never by a page load.</summary>
public sealed class ShareUsageTests
{
    [Fact]
    public async Task The_measure_counts_every_file_of_the_share_and_is_stored_in_the_cache()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var storage = host.Services.GetRequiredService<IStockageFichiers>();
        var service = host.Services.GetRequiredService<ShareUsageService>();
        var before = service.MeasureNow()!; // the test root also holds other files (key ring)
        Directory.CreateDirectory(Path.Combine(storage.CheminRacine, "document", "sub"));
        await File.WriteAllBytesAsync(Path.Combine(storage.CheminRacine, "document", "a.pdf"), new byte[10]);
        await File.WriteAllBytesAsync(Path.Combine(storage.CheminRacine, "document", "sub", "b.pdf"), new byte[25]);

        var usage = service.MeasureNow();

        Assert.NotNull(usage);
        Assert.Equal(35, usage!.UsedBytes - before.UsedBytes);
        Assert.Equal(2, usage.FileCount - before.FileCount);
        Assert.Same(usage, host.Services.GetRequiredService<ShareUsageCache>().Current);
    }

    [Theory]
    [InlineData(0, 0, 2.0)]   // midnight: 2 h to go
    [InlineData(1, 30, 0.5)]  // 01:30: 30 min to go
    [InlineData(2, 0, 24.0)]  // exactly 02:00: tomorrow
    [InlineData(14, 0, 12.0)] // 14:00: 12 h to go
    public void The_next_run_is_the_next_2_am_local_time(int hour, int minute, double expectedHours)
    {
        var now = new DateTimeOffset(2026, 11, 9, hour, minute, 0, TimeSpan.FromHours(1));

        Assert.Equal(TimeSpan.FromHours(expectedHours), ShareUsageService.DelayUntilNextRun(now));
    }

    [Fact]
    public void The_supervision_page_never_walks_the_share_by_itself()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "Controllers", "SupervisionController.cs"));
        var index = source[source.IndexOf("public async Task<IActionResult> Index(", StringComparison.Ordinal)..source.IndexOf("public async Task<IActionResult> Coherence(", StringComparison.Ordinal)];

        Assert.DoesNotContain("Directory.GetFiles", index);
        Assert.DoesNotContain("EnumerateFiles", index);
    }

    [Fact]
    public async Task A_failed_measure_keeps_the_previous_one()
    {
        var cache = new ShareUsageCache();
        var previous = new ShareUsage(3, 300, DateTimeOffset.UtcNow);
        cache.Set(previous);
        var service = new ShareUsageService(DispatchProxy.Create<IStockageFichiers, BrokenStorage>(), cache, new FakeTimeProvider(), NullLogger<ShareUsageService>.Instance);

        Assert.Null(service.MeasureNow());
        Assert.Same(previous, cache.Current);
        await Task.CompletedTask;
    }

    // Every member of the storage fails like an unreachable share.
    public class BrokenStorage : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw new IOException("share unreachable");
    }
}
