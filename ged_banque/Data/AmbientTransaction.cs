using System.Data;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Data;

/// <summary>
/// Runs work inside a transaction, joining the one already open on the context instead of opening a nested one.
/// A service that numbers or creates something can therefore be used alone (it commits) or inside a larger
/// operation (the outer transaction commits or rolls back everything together).
/// </summary>
public static class AmbientTransaction
{
    public static async Task<T> RunAsync<T>(
        DbContext context, Func<Task<T>> work, IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default)
    {
        if (context.Database.CurrentTransaction is not null)
            return await work(); // join: the owner of the transaction decides when to commit

        await using var transaction = await context.Database.BeginTransactionAsync(isolationLevel, cancellationToken);
        var result = await work();
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public static Task RunAsync(
        DbContext context, Func<Task> work, IsolationLevel isolationLevel = IsolationLevel.ReadCommitted,
        CancellationToken cancellationToken = default) =>
        RunAsync<object?>(context, async () => { await work(); return null; }, isolationLevel, cancellationToken);
}
