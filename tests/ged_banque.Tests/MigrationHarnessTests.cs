using ged_banque.Data;
using ged_banque.Tests.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Migration harness. Every migration shipped from now on must keep these two paths working:
/// (a) from an old snapshot and (b) from the head at plan time, with legacy rows inserted in plain SQL.
/// Each test owns its database (not the shared collection).
/// </summary>
public sealed class MigrationHarnessTests
{
    private const string OldSnapshot = "20260905165518_FileCourrielsSortants";
    private const string HeadAtPlanTime = "20260905210514_EspaceDedieParTypeDocument";

    [Fact]
    public async Task Migrating_from_an_old_snapshot_to_the_latest_works()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);

            await db.Database.MigrateAsync(OldSnapshot);
            Assert.NotEmpty(await db.Database.GetPendingMigrationsAsync());

            await db.Database.MigrateAsync();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task Migrating_from_the_head_with_legacy_rows_to_the_latest_keeps_the_data()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync(HeadAtPlanTime);

            // Legacy rows are inserted with plain SQL: they must survive every later migration.
            await ExecuteAsync(name,
                "INSERT INTO Directions (Id, Code, Nom, DateCreation) VALUES (NEWID(), N'LEG', N'Direction héritée', GETDATE())");

            await db.Database.MigrateAsync();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(1, await db.Directions.CountAsync(d => d.Code == "LEG"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task AddAuditLogMaxLengths_refuses_to_truncate_an_existing_row_then_succeeds_on_valid_data()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync(HeadAtPlanTime);

            var id = Guid.NewGuid();
            await ExecuteAsync(name,
                "INSERT INTO AuditLogs (Id, Acteur, Cible, Details, DateHeure, DateCreation, Resultat, TypeAction) " +
                $"VALUES ('{id}', REPLICATE(N'a', 2000), N'cible', N'details', GETDATE(), GETDATE(), 0, 0)");

            // The row is longer than the new limit: the migration stops with its own message and changes nothing.
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
            Assert.Contains("AddAuditLogMaxLengths", Flatten(failure));
            Assert.Equal(2000, await ScalarAsync(name, $"SELECT LEN([Acteur]) FROM [AuditLogs] WHERE [Id] = '{id}'"));
            Assert.Equal(-1, await ScalarAsync(name,
                "SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('AuditLogs') AND name = 'Acteur'"));

            // Once the data is acceptable (a decision taken with the DPO), the migration goes through, untruncated.
            await ExecuteAsync(name, $"UPDATE [AuditLogs] SET [Acteur] = REPLICATE(N'a', 900) WHERE [Id] = '{id}'");
            await db.Database.MigrateAsync();

            Assert.Equal(900, await ScalarAsync(name, $"SELECT LEN([Acteur]) FROM [AuditLogs] WHERE [Id] = '{id}'"));
            Assert.Equal(2048, await ScalarAsync(name,
                "SELECT max_length FROM sys.columns WHERE object_id = OBJECT_ID('AuditLogs') AND name = 'Acteur'"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task AddUniquePendingAccessRequest_keeps_the_latest_pending_request_and_marks_older_duplicates()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261108201553_AddAuditLogMaxLengths");
            await using var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name)); // the model minus the newest columns
            var (_, seeded, employe) = await SeedBasicAsync(seed, name);
            var document = seeded[0];
            var oldest = new ged_banque.Models.DemandeAccesDocument
            {
                DocumentId = document.Id, DemandeurId = employe.Id, DateDemande = new DateTime(2026, 1, 1), Motif = "a", Numero = 9001
            };
            var latest = new ged_banque.Models.DemandeAccesDocument
            {
                DocumentId = document.Id, DemandeurId = employe.Id, DateDemande = new DateTime(2026, 1, 2), Motif = "b", Numero = 9002
            };
            db.DemandesAcces.AddRange(oldest, latest);
            await db.SaveChangesAsync();

            await db.Database.MigrateAsync();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(2, await ScalarAsync(name, "SELECT COUNT(*) FROM [DemandesAcces] WHERE [Numero] IN (9001, 9002)")); // nothing deleted
            Assert.Equal(2, await ScalarAsync(name, "SELECT [Statut] FROM [DemandesAcces] WHERE [Numero] = 9001"));
            Assert.Equal(0, await ScalarAsync(name, "SELECT [Statut] FROM [DemandesAcces] WHERE [Numero] = 9002"));
            Assert.Equal(1, await ScalarAsync(name,
                "SELECT COUNT(*) FROM [DemandesAcces] WHERE [Numero] = 9001 AND [MotifDecision] = N'Doublon'"));

            // The index now refuses a second pending request for the same pair.
            await using var again = NewContext(name);
            again.DemandesAcces.Add(new ged_banque.Models.DemandeAccesDocument
            {
                DocumentId = document.Id, DemandeurId = employe.Id, DateDemande = DateTime.Now, Motif = "c", Numero = 9003
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync());
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task RestrictDirectionDeleteOnDocumentAccess_keeps_every_join_row_and_restricts_the_direction_key()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261108232912_AddUniquePendingAccessRequest");
            await using var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name));
            var (directions, documents, _) = await SeedBasicAsync(seed, name);
            foreach (var document in documents)
            {
                document.VisibleParTous = false;
                foreach (var direction in directions) document.DirectionsAutorisees.Add(direction);
            }

            await seed.SaveChangesAsync();
            var before = await ScalarAsync(name, "SELECT COUNT(*) FROM [DocumentDirectionAcces]");
            Assert.True(before > 0);

            await db.Database.MigrateAsync();

            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(before, await ScalarAsync(name, "SELECT COUNT(*) FROM [DocumentDirectionAcces]")); // no join row lost

            // Direction key: NO_ACTION (a referenced direction cannot be deleted). Document key: CASCADE.
            Assert.Equal(1, await ScalarAsync(name,
                "SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('DocumentDirectionAcces') " +
                "AND referenced_object_id = OBJECT_ID('Directions') AND delete_referential_action_desc = 'NO_ACTION'"));
            Assert.Equal(1, await ScalarAsync(name,
                "SELECT COUNT(*) FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('DocumentDirectionAcces') " +
                "AND referenced_object_id = OBJECT_ID('Documents') AND delete_referential_action_desc = 'CASCADE'"));

            // The join columns are unchanged.
            Assert.Equal(2, await ScalarAsync(name,
                "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('DocumentDirectionAcces') " +
                "AND name IN ('DirectionsAutoriseesId', 'DocumentsAutorisesId')"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    /// <summary>
    /// A minimal dataset for a database that is NOT at the head: the user row is inserted in plain SQL with the
    /// columns every schema has had since the start (the current model knows columns that older schemas lack).
    /// </summary>
    private static async Task<(List<ged_banque.Models.Direction> Directions, List<ged_banque.Models.Document> Documents, ged_banque.Models.Employe Employe)>
        SeedBasicAsync(ApplicationDbContext db, string databaseName)
    {
        var userId = Guid.NewGuid().ToString();
        await ExecuteAsync(databaseName,
            "INSERT INTO AspNetUsers (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, " +
            "PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, EstActif) " +
            $"VALUES ('{userId}', N'u@x.com', N'U@X.COM', N'u@x.com', N'U@X.COM', 1, 0, 0, 1, 0, 1)");

        var directions = new List<ged_banque.Models.Direction>
        {
            new() { Code = "MA", Nom = "Direction A" }, new() { Code = "MB", Nom = "Direction B" }
        };
        var type = new ged_banque.Models.TypeDocument { Nom = "T", CodeReference = "TT", Description = "d", Slug = "t" };
        var category = new ged_banque.Models.Categorie { Nom = "C", TypeDocument = type };
        var employe = new ged_banque.Models.Employe
        {
            Matricule = "MIG-0001", Nom = "N", Prenom = "P", UtilisateurId = userId, Direction = directions[0]
        };
        var documents = Enumerable.Range(1, 2).Select(i => new ged_banque.Models.Document
        {
            Reference = $"MIG-{i}", Titre = "t", DatePublication = new DateTime(2026, 1, 1), Employe = employe,
            Direction = directions[0], Categorie = category, TypeDocument = type
        }).ToList();

        db.Directions.AddRange(directions);
        db.Documents.AddRange(documents);
        await db.SaveChangesAsync();
        return (directions, documents, employe);
    }

    [Fact]
    public async Task EnforceUniqueEmail_stops_with_a_readable_message_on_duplicates_then_succeeds_on_clean_data()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109001732_AddEmailBodyExpiry");

            string User(string id, string email) =>
                "INSERT INTO AspNetUsers (Id, UserName, NormalizedUserName, Email, NormalizedEmail, EmailConfirmed, " +
                "PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, EstActif, MustChangePassword) " +
                $"VALUES ('{id}', N'{id}', N'{id.ToUpperInvariant()}', N'{email}', N'{email.ToUpperInvariant()}', 1, 0, 0, 1, 0, 1, 0)";
            await ExecuteAsync(name, User("a", "dup@x.com"));
            await ExecuteAsync(name, User("b", "DUP@x.com"));

            var failure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
            Assert.Contains("EnforceUniqueEmail", Flatten(failure));
            Assert.Contains("DUPLICATE_EMAIL", Flatten(failure));
            Assert.Equal(2, await ScalarAsync(name, "SELECT COUNT(*) FROM [AspNetUsers]")); // nothing merged or deleted

            // Once the business has decided (here: one account is renamed), the migration goes through.
            await ExecuteAsync(name, "UPDATE AspNetUsers SET Email = N'other@x.com', NormalizedEmail = N'OTHER@X.COM' WHERE Id = 'b'");
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(1, await ScalarAsync(name,
                "SELECT COUNT(*) FROM sys.indexes WHERE name = 'EmailIndex' AND is_unique = 1 AND filter_definition IS NOT NULL"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task EnforceUniqueEmail_stops_when_a_normalized_address_disagrees_with_the_email()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109001732_AddEmailBodyExpiry");
            await ExecuteAsync(name,
                "INSERT INTO AspNetUsers (Id, UserName, Email, NormalizedEmail, EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, " +
                "LockoutEnabled, AccessFailedCount, EstActif, MustChangePassword) VALUES ('c', N'c', N'c@x.com', N'AUTRE@X.COM', 1, 0, 0, 1, 0, 1, 0)");

            var failure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
            Assert.Contains("NORMALIZED_EMAIL_MISMATCH", Flatten(failure));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task AccessRequestStatusConcurrencyAndRepair_repairs_accepted_requests_without_dates()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109014526_EnforceUniqueEmail");
            await using var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name));
            var (_, documents, employe) = await SeedBasicAsync(seed, name);

            ged_banque.Models.DemandeAccesDocument Accepted(int number, DateTime decided, ged_banque.Models.Document document) => new()
            {
                Document = document, DemandeurId = employe.Id, DateDemande = decided.AddHours(-1), DateTraitement = decided, Motif = "m",
                Numero = number, Statut = ged_banque.Models.Enums.StatutDemandeAcces.Acceptee, CheminFichierTemporaire = $"temporaire/Demande_{number}/f.pdf"
            };
            seed.DemandesAcces.AddRange(Accepted(9101, DateTime.Now.AddHours(-2), documents[0]), Accepted(9102, DateTime.Now.AddDays(-3), documents[1]));
            await seed.SaveChangesAsync();

            await db.Database.MigrateAsync();

            // Still inside the 24 h window: dates computed from the decision.
            Assert.Equal(1, await ScalarAsync(name, "SELECT COUNT(*) FROM [DemandesAcces] WHERE [Numero] = 9101 AND [Statut] = 1 AND [DateExpirationAcces] IS NOT NULL AND [DateMiseADisposition] = [DateTraitement]"));
            // Outside it: revoked, and the temporary path is KEPT so that the purge deletes the file before clearing it.
            Assert.Equal(1, await ScalarAsync(name, "SELECT COUNT(*) FROM [DemandesAcces] WHERE [Numero] = 9102 AND [Statut] = 3 AND [CheminFichierTemporaire] IS NOT NULL"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task ReferenceDataConstraints_stops_on_duplicates_and_succeeds_without()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109050337_AccessRequestStatusConcurrencyAndRepair");
            await ExecuteAsync(name, "INSERT INTO Directions (Id, Code, Nom, DateCreation) VALUES (NEWID(), N'DUP', N'A', GETDATE()), (NEWID(), N'DUP', N'B', GETDATE())");

            var failure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
            Assert.Contains("ReferenceDataConstraints", Flatten(failure));
            Assert.Contains("même code", Flatten(failure));
            Assert.Equal(2, await ScalarAsync(name, "SELECT COUNT(*) FROM [Directions] WHERE [Code] = N'DUP'")); // nothing touched

            await ExecuteAsync(name, "UPDATE Directions SET Code = N'DUP2' WHERE Nom = N'B'");
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(1, await ScalarAsync(name, "SELECT COUNT(*) FROM sys.indexes WHERE name LIKE 'IX_Directions_Code' AND is_unique = 1"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task ReferenceDataConstraints_also_stops_on_duplicate_type_names_and_duplicate_categories_then_succeeds()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109050337_AccessRequestStatusConcurrencyAndRepair");
            await ExecuteAsync(name, "DELETE FROM Categories; DELETE FROM TypesDocument; " +
                "INSERT INTO TypesDocument (Id, Nom, Description, Slug, CodeReference, DernierNumero, EstEspaceDedie, DateCreation) VALUES " +
                "(NEWID(), N'Dup type', N'', N'dup-1', N'D1', 0, 1, GETDATE()), (NEWID(), N'Dup type', N'', N'dup-2', N'D2', 0, 1, GETDATE())");

            var typeFailure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
            Assert.Contains("même nom", Flatten(typeFailure));
            Assert.Equal(2, await ScalarAsync(name, "SELECT COUNT(*) FROM [TypesDocument] WHERE [Nom] = N'Dup type'")); // nothing renamed or merged

            await ExecuteAsync(name, "UPDATE TypesDocument SET Nom = N'Other type' WHERE Slug = N'dup-2'; " +
                "INSERT INTO Categories (Id, Nom, Description, TypeDocumentId, DateCreation) SELECT NEWID(), N'Same', N'', Id, GETDATE() FROM TypesDocument WHERE Slug = N'dup-1'; " +
                "INSERT INTO Categories (Id, Nom, Description, TypeDocumentId, DateCreation) SELECT NEWID(), N'Same', N'', Id, GETDATE() FROM TypesDocument WHERE Slug = N'dup-1'");

            var categoryFailure = await Assert.ThrowsAnyAsync<Exception>(() => db.Database.MigrateAsync());
            Assert.Contains("deux catégories de même nom", Flatten(categoryFailure));
            Assert.Equal(2, await ScalarAsync(name, "SELECT COUNT(*) FROM [Categories] WHERE [Nom] = N'Same'"));

            await ExecuteAsync(name, "UPDATE TOP (1) Categories SET Nom = N'Different' WHERE Nom = N'Same'");
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(2, await ScalarAsync(name, "SELECT COUNT(*) FROM sys.indexes WHERE (name LIKE 'IX_TypesDocument_Nom' OR name LIKE 'IX_Categories_TypeDocumentId_Nom') AND is_unique = 1"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task DocumentIntegrity_repairs_duplicate_active_versions_and_numbers_and_fills_ArchivedVia()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109053021_AddEmailLease");
            await using var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name));
            var (_, documents, _) = await SeedBasicAsync(seed, name);

            ged_banque.Models.VersionDocument V(ged_banque.Models.Document d, int number, bool active) => new()
            {
                Document = d, NumeroVersion = number, EstActive = active, CheminFichier = $"document/{d.Id}/{number}.pdf",
                DateDebutValidite = new DateTime(2026, 1, number), DateFinValidite = active ? null : new DateTime(2026, 2, 1)
            };
            // doc 0: two ACTIVE versions; doc 1: the same number twice.
            seed.Versions.AddRange(V(documents[0], 1, true), V(documents[0], 2, true), V(documents[1], 1, false), V(documents[1], 1, true));
            documents[0].Statut = ged_banque.Models.Enums.StatutDocument.Archive;
            documents[1].Statut = ged_banque.Models.Enums.StatutDocument.Archive;
            documents[1].EstImporte = true;
            await seed.SaveChangesAsync();

            await db.Database.MigrateAsync();

            var d0 = documents[0].Id; var d1 = documents[1].Id;
            Assert.Equal(1, await ScalarAsync(name, $"SELECT COUNT(*) FROM [Versions] WHERE [DocumentId] = '{d0}' AND [EstActive] = 1"));
            Assert.Equal(2, await ScalarAsync(name, $"SELECT [NumeroVersion] FROM [Versions] WHERE [DocumentId] = '{d0}' AND [EstActive] = 1")); // the highest stays active
            Assert.Equal(2, await ScalarAsync(name, $"SELECT COUNT(DISTINCT [NumeroVersion]) FROM [Versions] WHERE [DocumentId] = '{d1}'"));
            Assert.Equal(4, await ScalarAsync(name, "SELECT COUNT(*) FROM [Versions]")); // nothing deleted
            Assert.Equal(1, await ScalarAsync(name, $"SELECT [ArchivedVia] FROM [Documents] WHERE [Id] = '{d0}'")); // Single
            Assert.Equal(3, await ScalarAsync(name, $"SELECT [ArchivedVia] FROM [Documents] WHERE [Id] = '{d1}'")); // Import
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    [Fact]
    public async Task AddManagedByHumanResources_flags_only_the_notes_de_service_and_procedures()
    {
        var name = await TestDatabase.CreateAsync();
        try
        {
            await using var db = NewContext(name);
            await db.Database.MigrateAsync("20261109105858_AddLockoutCount");
            await using var seed = LegacySchemaContext.Open(TestDatabase.ConnectionString(name));
            foreach (var code in new[] { "NSE", "PRO", "CTR" })
                seed.TypesDocument.Add(new ged_banque.Models.TypeDocument { Nom = "Type " + code, CodeReference = code, Slug = code.ToLowerInvariant() });
            await seed.SaveChangesAsync();

            await db.Database.MigrateAsync();

            Assert.Equal(1, await ScalarAsync(name, "SELECT [ManagedByHumanResources] FROM [TypesDocument] WHERE [CodeReference] = 'NSE'"));
            Assert.Equal(1, await ScalarAsync(name, "SELECT [ManagedByHumanResources] FROM [TypesDocument] WHERE [CodeReference] = 'PRO'"));
            Assert.Equal(0, await ScalarAsync(name, "SELECT [ManagedByHumanResources] FROM [TypesDocument] WHERE [CodeReference] = 'CTR'"));
        }
        finally
        {
            await TestDatabase.DropAsync(name);
        }
    }

    private static string Flatten(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
            messages.Add(current.Message);
        return string.Join(" || ", messages);
    }

    private static async Task<int> ScalarAsync(string databaseName, string sql)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString(databaseName));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static ApplicationDbContext NewContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(TestDatabase.ConnectionString(databaseName))
            .Options;
        return new ApplicationDbContext(options);
    }

    private static async Task ExecuteAsync(string databaseName, string sql)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString(databaseName));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
