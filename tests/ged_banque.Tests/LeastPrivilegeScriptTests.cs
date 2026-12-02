using ged_banque.Data;
using ged_banque.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.1: after scripts/sql-least-privilege.sql the application account can insert audit rows but never change or delete them.</summary>
public sealed class LeastPrivilegeScriptTests
{
    private const string User = "ged_app_test";

    private static async Task<int> TryAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"EXECUTE AS USER = '{User}'; BEGIN TRY {sql}; SELECT 0; END TRY BEGIN CATCH SELECT ERROR_NUMBER(); END CATCH; REVERT;";
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task The_script_keeps_audit_tables_insert_only_and_leaves_the_rest_usable()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using (var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(TestDatabase.ConnectionString(name)).Options))
                await db.Database.MigrateAsync();

            await using var connection = new SqlConnection(TestDatabase.ConnectionString(name));
            await connection.OpenAsync();

            // The script runs as written (sqlcmd variable replaced); the user exists without a login, so the CREATE USER is skipped.
            var script = (await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.Root, "scripts", "sql-least-privilege.sql"))).Replace("$(AppLogin)", User);
            await using (var setup = connection.CreateCommand())
            {
                setup.CommandText = $"CREATE USER [{User}] WITHOUT LOGIN;";
                await setup.ExecuteNonQueryAsync();
            }

            await using (var run = connection.CreateCommand())
            {
                run.CommandText = script;
                await run.ExecuteNonQueryAsync();
            }

            var id = Guid.NewGuid();
            Assert.Equal(0, await TryAsync(connection,
                $"INSERT INTO [AuditLogs] ([Id],[DateCreation],[DateHeure],[Acteur],[TypeAction],[Cible],[Details],[Resultat]) VALUES ('{id}', SYSDATETIME(), SYSDATETIME(), N'a', 0, N'c', N'd', 0)"));
            Assert.Equal(0, await TryAsync(connection, "DECLARE @n int = (SELECT COUNT(*) FROM [AuditLogs])"));

            const int PermissionDenied = 229;
            Assert.Equal(PermissionDenied, await TryAsync(connection, $"UPDATE [AuditLogs] SET [Details] = N'x' WHERE [Id] = '{id}'"));
            Assert.Equal(PermissionDenied, await TryAsync(connection, $"DELETE FROM [AuditLogs] WHERE [Id] = '{id}'"));
            Assert.Equal(PermissionDenied, await TryAsync(connection, "UPDATE [AnomaliesLog] SET [EstResolue] = 1"));
            Assert.Equal(PermissionDenied, await TryAsync(connection, "DELETE FROM [AnomaliesLog]"));

            // The rest of the application data stays writable, and the schema is not.
            Assert.Equal(0, await TryAsync(connection, "UPDATE [Directions] SET [Nom] = [Nom]"));
            Assert.Equal(262, await TryAsync(connection, "CREATE TABLE [dbo].[Intruder] ([Id] int)"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }
}
