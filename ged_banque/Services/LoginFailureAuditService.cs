using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>Counts failed sign-ins of unknown accounts by client address instead of writing one audit row each.</summary>
public interface ILoginFailureAggregator
{
    void Record(string? ipAddress);

    /// <summary>Writes one audit row per address counted so far and starts a new window.</summary>
    Task FlushAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Anonymous sign-in failures (unknown e-mail) can be sent in any number by anyone. They are counted in memory per
/// client address and, at the end of every window and at shutdown, ONE new audit row per address is inserted.
/// Audit rows are never updated (compatible with a DENY UPDATE, DELETE on the table).
/// </summary>
public sealed class LoginFailureAuditService(
    IServiceScopeFactory scopes,
    IOptions<AuditOptions> options,
    TimeProvider time,
    ILogger<LoginFailureAuditService> logger) : BackgroundService, ILoginFailureAggregator
{
    private const int MaxTrackedAddresses = 10_000;
    private const string OverflowKey = "autres adresses";
    private const int FinalFlushAttempts = 4;

    private readonly object _gate = new();
    private Dictionary<string, Bucket> _buckets = new();
    private Task? _stopping;

    private sealed class Bucket
    {
        public int Count;
        public DateTime First;
        public DateTime Last;
    }

    public void Record(string? ipAddress)
    {
        var key = string.IsNullOrWhiteSpace(ipAddress) ? "adresse inconnue" : ipAddress;
        var now = time.GetLocalNow().DateTime;

        lock (_gate)
        {
            // Bounded memory: past the cap, new addresses are counted together.
            if (!_buckets.ContainsKey(key) && _buckets.Count >= MaxTrackedAddresses)
                key = OverflowKey;

            if (!_buckets.TryGetValue(key, out var bucket))
                _buckets[key] = bucket = new Bucket { First = now };

            bucket.Count++;
            bucket.Last = now;
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        Dictionary<string, Bucket> pending;
        lock (_gate)
        {
            if (_buckets.Count == 0) return;
            pending = _buckets;
            _buckets = new Dictionary<string, Bucket>();
        }

        foreach (var (address, bucket) in pending)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
                await audit.JournaliserTentativeAsync(
                    $"Anonyme ({address})",
                    TypeActionAudit.ConnexionEchouee,
                    $"{bucket.Count} échec(s) de connexion avec un compte inconnu entre {bucket.First:dd/MM/yyyy HH:mm:ss} et {bucket.Last:HH:mm:ss}.");
            }
            catch (Exception ex)
            {
                // Never lose the count and never block: put it back, the next window tries again.
                logger.LogError(ex, "The aggregated sign-in failure row for {Address} could not be written.", address);
                Restore(address, bucket);
            }
        }
    }

    private void Restore(string address, Bucket bucket)
    {
        lock (_gate)
        {
            if (_buckets.TryGetValue(address, out var current))
            {
                current.Count += bucket.Count;
                current.First = bucket.First < current.First ? bucket.First : current.First;
            }
            else if (_buckets.Count < MaxTrackedAddresses)
            {
                _buckets[address] = bucket;
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.Value.LoginFailureWindowMinutes), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await FlushAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutdown: the final flush happens in StopAsync.
        }
    }

    // The host may call StopAsync more than once, concurrently (disposal after an explicit stop). Every caller must wait for
    // the SAME final write: a second call that returned early let the host release its services under the first one's insert.
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate) return _stopping ??= StopOnceAsync(cancellationToken);
    }

    private async Task StopOnceAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        // The window in progress is written at shutdown (never lost with the process). A failed write is put back by
        // FlushAsync and there is no "next window" at shutdown, so it is retried a few times (transient SQL errors).
        for (var attempt = 1; attempt <= FinalFlushAttempts; attempt++)
        {
            await FlushAsync(CancellationToken.None);
            if (!HasPending) return;

            if (attempt < FinalFlushAttempts)
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), CancellationToken.None);
        }

        logger.LogError("The aggregated sign-in failures of the last window could not be written at shutdown.");
    }

    private bool HasPending
    {
        get { lock (_gate) return _buckets.Count > 0; }
    }
}
