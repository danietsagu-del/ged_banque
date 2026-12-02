using ged_banque.Data;
using ged_banque.Services;

namespace ged_banque.Infrastructure;

/// <summary>
/// Runs the startup schema checks and the seed WITHOUT letting a database outage crash the process: the site then answers
/// "not ready" (503, health endpoints still work) and <see cref="SchemaRecoveryService"/> tries again until the database is back.
/// </summary>
public sealed class SchemaInitializer(IServiceScopeFactory scopes, SchemaState state, IStockageFichiers storage, ILogger<SchemaInitializer> logger)
{
    public async Task<bool> TryInitializeAsync()
    {
        try
        {
            using var scope = scopes.CreateScope();
            state.IsReady = await DbInitializer.InitialiserAsync(scope.ServiceProvider);

            // The three spaces must be real folders of one share: a link or a DFS redirection is refused (readiness says so too).
            var violations = StorageLayoutCheck.Violations(storage.CheminRacine);
            if (violations.Count > 0)
                logger.LogCritical("Storage spaces redirected by a link (junction, symbolic link or DFS folder): {Spaces}. The site reports 'not ready'.", string.Join(", ", violations));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogCritical(ex, "The startup checks could not run (database unavailable?): the site answers 'not ready' and retries.");
            state.IsReady = false;
        }

        return state.IsReady;
    }
}

/// <summary>While the schema is not ready, retries the startup checks at a fixed interval (a deployed bundle or a returning database heals the site).</summary>
public sealed class SchemaRecoveryService(SchemaInitializer initializer, SchemaState state, TimeProvider time) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                if (!state.IsReady)
                    await initializer.TryInitializeAsync();
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }
}
