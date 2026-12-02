using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>
/// Every night at 03:00 (local time): the whole coherence inventory is recorded as open anomalies (READ-ONLY: nothing is
/// repaired, moved or deleted), one thirtieth of the stock has its content hash checked (so the whole stock is seen in 30
/// days), and the temporary leftovers are swept.
/// </summary>
public sealed class StorageScanService(
    IServiceScopeFactory scopes, IOptions<BackgroundServicesOptions> options, TimeProvider time, ILogger<StorageScanService> logger) : BackgroundService
{
    public static readonly TimeSpan NightlyAt = TimeSpan.FromHours(3);

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var scope = scopes.CreateScope();
            if (!scope.ServiceProvider.GetRequiredService<SchemaState>().IsReady) return; // schema not ready: the scan runs again tomorrow
            var service = scope.ServiceProvider.GetRequiredService<IStorageConsistencyService>();

            var report = await service.AnalyzeAsync(cancellationToken);
            int recorded = await service.RecordAnomaliesAsync(report, cancellationToken);
            int bucket = time.GetLocalNow().DayOfYear % StorageConsistencyService.HashBuckets;
            int differences = await service.VerifyHashesAsync(bucket, cancellationToken);
            int swept = await service.SweepTemporaryAsync(cancellationToken);

            logger.LogInformation("Nightly storage scan: {Issues} version issue(s), {Lost} lost version(s), {Recorded} new anomaly(ies), {Hash} hash difference(s) in slice {Bucket}, {Swept} leftover(s) swept.",
                report.VersionIssues.Count, report.LostVersions.Count, recorded, differences, bucket, swept);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The nightly storage scan failed; it will run again tomorrow.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.StorageScanEnabled)
        {
            logger.LogWarning("The nightly storage scan is disabled (BackgroundServices:StorageScanEnabled=false).");
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(ShareUsageService.DelayUntilNextRun(time.GetLocalNow(), NightlyAt), time, stoppingToken);
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }
}
