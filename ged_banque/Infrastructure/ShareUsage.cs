using ged_banque.Services;

namespace ged_banque.Infrastructure;

/// <summary>Size and file count of the whole storage root, as of a given moment.</summary>
public sealed record ShareUsage(int FileCount, long UsedBytes, DateTimeOffset MeasuredAt);

/// <summary>The last measure of the share. The supervision page reads it: it never walks the share itself.</summary>
public sealed class ShareUsageCache
{
    private volatile ShareUsage? _current;

    public ShareUsage? Current => _current;

    public void Set(ShareUsage usage) => _current = usage;
}

/// <summary>
/// Walks the share ONCE per night (02:00, local time) and once right after startup, in the background: on a file server with
/// millions of files a walk at every page load would stall both the page and the server.
/// </summary>
public sealed class ShareUsageService(
    IStockageFichiers storage, ShareUsageCache cache, TimeProvider time, ILogger<ShareUsageService> logger) : BackgroundService
{
    public static readonly TimeSpan NightlyAt = TimeSpan.FromHours(2);

    public ShareUsage? MeasureNow()
    {
        try
        {
            var root = storage.CheminRacine;
            int count = 0;
            long bytes = 0;

            if (Directory.Exists(root))
            {
                foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    count++;
                    bytes += file.Length;
                }
            }

            var usage = new ShareUsage(count, bytes, time.GetUtcNow());
            cache.Set(usage);
            return usage;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The share could not be measured; the previous measure (if any) is kept.");
            return null;
        }
    }

    /// <summary>Delay until the next 02:00 local time.</summary>
    public static TimeSpan DelayUntilNextRun(DateTimeOffset localNow) => DelayUntilNextRun(localNow, NightlyAt);

    /// <summary>Delay until the next occurrence of a time of day (local time).</summary>
    public static TimeSpan DelayUntilNextRun(DateTimeOffset localNow, TimeSpan at)
    {
        var next = new DateTimeOffset(localNow.Date.Add(at), localNow.Offset);
        if (next <= localNow) next = next.AddDays(1);
        return next - localNow;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield(); // never delay the startup of the site
            MeasureNow();

            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(DelayUntilNextRun(time.GetLocalNow()), time, stoppingToken);
                MeasureNow();
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }
}
