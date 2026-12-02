using Microsoft.Data.SqlClient;

namespace ged_banque.Tests.Infrastructure;

/// <summary>
/// Creates and drops throw-away LocalDB databases named <c>ged_banque_tests_{guid}</c>.
/// Read-committed snapshot isolation is switched on right after creation and BEFORE any migration,
/// so that no pooled connection exists yet and the tests run under the same isolation as production.
/// </summary>
internal static class TestDatabase
{
    public const string Prefix = "ged_banque_tests_";

    private const string Server = @"Server=(localdb)\mssqllocaldb;Trusted_Connection=True;Connect Timeout=60";

    private static readonly SemaphoreSlim PurgeLock = new(1, 1);
    private static bool _purged;

    public static string ConnectionString(string databaseName) =>
        $"{Server};Database={databaseName};MultipleActiveResultSets=false";

    private static string MasterConnectionString => $"{Server};Database=master";

    public static async Task<string> CreateAsync()
    {
        await PurgeStaleOnceAsync();

        // The name only contains a prefix and hexadecimal digits, so it is safe to inline.
        var name = Prefix + Guid.NewGuid().ToString("N");

        await using var connection = new SqlConnection(MasterConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"CREATE DATABASE [{name}]");
        await ExecuteAsync(connection, $"ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE");
        return name;
    }

    public static async Task DropAsync(string databaseName)
    {
        // Clears ONLY the pool of this database. ClearAllPools() would also close the pooled connections of every
        // other host running in parallel in the same test process and make their queries fail at random.
        using (var pooled = new SqlConnection(ConnectionString(databaseName)))
            SqlConnection.ClearPool(pooled);

        await using var connection = new SqlConnection(MasterConnectionString);
        await connection.OpenAsync();
        await ExecuteAsync(connection,
            $"IF DB_ID(N'{databaseName}') IS NOT NULL BEGIN " +
            $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
            $"DROP DATABASE [{databaseName}]; END");
    }

    /// <summary>Drops databases left behind by crashed runs (older than one hour), once per test run.</summary>
    private static async Task PurgeStaleOnceAsync()
    {
        await PurgeLock.WaitAsync();
        try
        {
            if (_purged) return;
            _purged = true;

            var stale = new List<string>();
            await using (var connection = new SqlConnection(MasterConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT name FROM sys.databases WHERE name LIKE @pattern AND create_date < DATEADD(HOUR, -1, GETDATE())";
                command.Parameters.AddWithValue("@pattern", Prefix + "%");
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    stale.Add(reader.GetString(0));
            }

            foreach (var name in stale)
                await DropAsync(name);
        }
        finally
        {
            PurgeLock.Release();
        }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }
}
