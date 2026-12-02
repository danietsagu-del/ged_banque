using System.Collections.Concurrent;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Security;

/// <summary>
/// Limits the password step of ADMINISTRATOR logins: 5 failures in 15 minutes block the pair (account, client address), and
/// <c>Security:AdminAccountMaxFailuresPerHour</c> failures in an hour block the account for every address (guessing spread over
/// several workstations of the administration network). Only networks allowed for administrators ever reach this limiter.
/// In memory: a restart clears it (the Identity lockout of other accounts is in the database).
/// </summary>
public interface IAdminLoginLimiter
{
    bool IsBlocked(string accountId, string clientAddress);

    /// <summary>Returns true when this failure is the one that blocks the pair or the account (the caller raises the alarm).</summary>
    bool RecordFailure(string accountId, string clientAddress);

    void Reset(string accountId, string clientAddress);
}

public sealed class AdminLoginLimiter(TimeProvider time, IOptions<SecurityOptions> options) : IAdminLoginLimiter
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan AccountWindow = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<(string, string), List<DateTimeOffset>> _failures = new();
    private readonly ConcurrentDictionary<string, List<DateTimeOffset>> _accountFailures = new();

    private int AccountMax => options.Value.AdminAccountMaxFailuresPerHour;

    public bool IsBlocked(string accountId, string clientAddress) =>
        Count(accountId, clientAddress) >= MaxFailures || AccountCount(accountId) >= AccountMax;

    public bool RecordFailure(string accountId, string clientAddress)
    {
        bool pairBlocks, accountBlocks;

        var pair = _failures.GetOrAdd((accountId, clientAddress), _ => []);
        lock (pair)
        {
            Trim(pair, Window);
            pair.Add(time.GetUtcNow());
            pairBlocks = pair.Count == MaxFailures;
        }

        var account = _accountFailures.GetOrAdd(accountId, _ => []);
        lock (account)
        {
            Trim(account, AccountWindow);
            account.Add(time.GetUtcNow());
            accountBlocks = account.Count == AccountMax;
        }

        return pairBlocks || accountBlocks;
    }

    public void Reset(string accountId, string clientAddress)
    {
        _failures.TryRemove((accountId, clientAddress), out _);
        _accountFailures.TryRemove(accountId, out _);
    }

    private int AccountCount(string accountId)
    {
        if (!_accountFailures.TryGetValue(accountId, out var list)) return 0;
        lock (list)
        {
            Trim(list, AccountWindow);
            return list.Count;
        }
    }

    private int Count(string accountId, string clientAddress)
    {
        if (!_failures.TryGetValue((accountId, clientAddress), out var list)) return 0;
        lock (list)
        {
            Trim(list, Window);
            return list.Count;
        }
    }

    private void Trim(List<DateTimeOffset> list, TimeSpan window) => list.RemoveAll(t => t <= time.GetUtcNow() - window);
}
