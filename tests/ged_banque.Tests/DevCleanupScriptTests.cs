using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The development-only script that replaced the clean-ups formerly run at every application start.</summary>
public sealed class DevCleanupScriptTests
{
    [Fact]
    public async Task The_script_removes_the_obsolete_type_and_merges_the_obsolete_direction()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlServer(TestDatabase.ConnectionString(name)).Options;
            await using (var db = new ApplicationDbContext(options))
            {
                await db.Database.MigrateAsync();

                var audit = new Direction { Nom = "Direction des Audits", Code = "AUD" };
                var obsolete = new Direction { Nom = "Ancienne DSI", Code = "DSI" };
                var type = new TypeDocument { Nom = "Type obsolète", CodeReference = "T001", Slug = "type-obsolete", Description = "x" };
                db.Directions.AddRange(audit, obsolete);
                db.TypesDocument.Add(type);
                db.Categories.Add(new Categorie { Nom = "Cat", Description = "x", TypeDocument = type });
                await db.SaveChangesAsync();
            }

            var script = await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.Root, "scripts", "dev-cleanup-obsolete-T001-DSI.sql"));
            await using (var connection = new SqlConnection(TestDatabase.ConnectionString(name)))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = script;
                await command.ExecuteNonQueryAsync();
            }

            await using var check = new ApplicationDbContext(options);
            Assert.False(await check.TypesDocument.AnyAsync(t => t.CodeReference == "T001"));
            Assert.False(await check.Categories.AnyAsync(c => c.Nom == "Cat"));
            Assert.False(await check.Directions.AnyAsync(d => d.Code == "DSI"));
            Assert.True(await check.Directions.AnyAsync(d => d.Code == "AUD"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }
}
