using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Data;

/// <summary>The application lock could not be obtained in time: an identical operation is running.</summary>
public sealed class AppLockTimeoutException(string resource)
    : Exception($"The application lock '{resource}' could not be obtained in time.")
{
    public string Resource { get; } = resource;
}

/// <summary>
/// SQL Server application lock (<c>sp_getapplock</c>) owned by the current transaction: it is released by the
/// commit or the rollback, never by hand. It serializes a business operation (numbering, account creation, admin
/// set changes) without blocking the readers of the tables.
/// </summary>
public static class SqlAppLock
{
    public const int DefaultTimeoutMilliseconds = 15_000;

    public static async Task AcquireAsync(
        DbContext context, string resource, int timeoutMilliseconds = DefaultTimeoutMilliseconds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(resource) || resource.Length > 255)
            throw new ArgumentException("The lock resource name must be 1 to 255 characters.", nameof(resource));

        // A transaction-owned lock without a transaction would be released immediately (or fail): refuse it.
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("SqlAppLock requires an open transaction: the lock is owned by the transaction.");

        var result = new SqlParameter("@rc", SqlDbType.Int) { Direction = ParameterDirection.Output };

        await context.Database.ExecuteSqlRawAsync(
            "EXEC @rc = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @timeout;",
            [result, new SqlParameter("@resource", resource), new SqlParameter("@timeout", timeoutMilliseconds)],
            cancellationToken);

        // 0 = granted at once, 1 = granted after waiting. Anything negative means it was NOT granted.
        var code = (int)result.Value;
        if (code >= 0) return;

        throw code == -1
            ? new AppLockTimeoutException(resource)
            : new InvalidOperationException($"sp_getapplock failed for '{resource}' (code {code}).");
    }
}
