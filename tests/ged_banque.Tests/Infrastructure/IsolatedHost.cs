using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ged_banque.Data;

namespace ged_banque.Tests.Infrastructure;

/// <summary>A host with its own database, storage and key folders, for tests that change settings or services.</summary>
public sealed class IsolatedHost : IAsyncDisposable
{
    public string Database { get; private init; } = string.Empty;
    public string Root { get; private init; } = string.Empty;
    public string KeysFolder => Path.Combine(Root, "keys");
    public GedWebApplicationFactory Factory { get; private init; } = null!;

    public static async Task<IsolatedHost> CreateAsync(
        IReadOnlyDictionary<string, string>? settings = null, Action<IServiceCollection>? configureServices = null,
        string? keysFolder = null)
    {
        var database = await TestDatabase.CreateAsync();
        var root = Path.Combine(Path.GetTempPath(), "ged_banque_tests_storage_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        var all = new Dictionary<string, string>
        {
            ["DataProtection:KeysPath"] = keysFolder ?? Path.Combine(root, "keys")
        };
        if (settings is not null)
            foreach (var (key, value) in settings) all[key] = value;

        return new IsolatedHost
        {
            Database = database,
            Root = root,
            Factory = new GedWebApplicationFactory(TestDatabase.ConnectionString(database), root, all, configureServices)
        };
    }

    public IServiceProvider Services => Factory.Services;

    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString(Database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default! : (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public ApplicationDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(TestDatabase.ConnectionString(Database)).Options);

    public async ValueTask DisposeAsync()
    {
        Factory.Dispose();
        await TestDatabase.DropAsync(Database);
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
