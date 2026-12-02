using ged_banque.Data;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// Guard tests: the EF model matches the migrations, and persisted enum values never change.
/// They do not start the application host, so they keep working even when the seed fails.
/// </summary>
public sealed class ModelGuardTests
{
    [Fact]
    public void Model_has_no_pending_changes_compared_to_the_migrations()
    {
        // No connection is opened: the check compares the model with the last migration snapshot.
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(@"Server=(localdb)\mssqllocaldb;Database=model_guard_unused;Trusted_Connection=True")
            .Options;
        using var db = new ApplicationDbContext(options);

        Assert.False(db.Database.HasPendingModelChanges(),
            "The model changed without a migration: run 'dotnet ef migrations add <Name> --project ged_banque'.");
    }

    // Enums are stored as integers (or filtered indexes use their literals). Existing values must never
    // change; new values may only be appended, so the check is "every pinned pair is still present".

    [Fact]
    public void StatutDemandeAcces_values_are_frozen() =>
        AssertPinned<StatutDemandeAcces>(new()
        {
            ["EnAttente"] = 0,
            ["Acceptee"] = 1,
            ["Refusee"] = 2,
            ["Revoquee"] = 3
        });

    [Fact]
    public void StatutCourriel_values_are_frozen() =>
        AssertPinned<StatutCourriel>(new()
        {
            ["EnAttente"] = 0,
            ["EnCours"] = 1,
            ["Envoye"] = 2,
            ["Echec"] = 3
        });

    [Fact]
    public void ArchivedVia_values_are_frozen() =>
        AssertPinned<ArchivedVia>(new()
        {
            ["None"] = 0,
            ["Single"] = 1,
            ["Mass"] = 2,
            ["Import"] = 3
        });

    [Fact]
    public void TypeActionAudit_values_are_frozen() =>
        AssertPinned<TypeActionAudit>(new()
        {
            ["Connexion"] = 0,
            ["ConnexionEchouee"] = 1,
            ["Deconnexion"] = 2,
            ["CreationDocument"] = 3,
            ["PublicationVersion"] = 4,
            ["ArchivageDocument"] = 5,
            ["ArchivageMasse"] = 6,
            ["DesarchivageDocument"] = 7,
            ["BlocageDocument"] = 8,
            ["DeblocageDocument"] = 9,
            ["ConsultationDocument"] = 10,
            ["TelechargementDocument"] = 11,
            ["DemandeAccesSoumise"] = 12,
            ["DemandeAccesAcceptee"] = 13,
            ["DemandeAccesRefusee"] = 14,
            ["DemandeAccesRevoquee"] = 15,
            ["ImportationDocuments"] = 16,
            ["ExportationListe"] = 17,
            ["AccountCreated"] = 18,
            ["AccountUpdated"] = 19,
            ["PasswordChanged"] = 20,
            ["PasswordResetSent"] = 21,
            ["PasswordResetCompleted"] = 22,
            ["AccountDeactivated"] = 23,
            ["AccountReactivated"] = 24,
            ["AccountUnlocked"] = 25,
            ["MfaEnrolled"] = 26,
            ["MfaReset"] = 27,
            ["BreakGlassUsed"] = 28,
            ["DirectionCreated"] = 29,
            ["DirectionUpdated"] = 30,
            ["DirectionDeleted"] = 31,
            ["DocumentTypeCreated"] = 32,
            ["DocumentTypeUpdated"] = 33,
            ["DocumentTypeDeleted"] = 34,
            ["CategoryCreated"] = 35,
            ["CategoryUpdated"] = 36,
            ["CategoryDeleted"] = 37,
            ["RequestAutoClosed"] = 38,
            ["StorageRepaired"] = 39,
            ["PublicationAnnounced"] = 40,
            ["ComplianceReportViewed"] = 45
        });

    private static void AssertPinned<TEnum>(Dictionary<string, int> pinned) where TEnum : struct, Enum
    {
        var actual = Enum.GetValues<TEnum>().ToDictionary(v => v.ToString(), v => Convert.ToInt32(v));

        foreach (var (name, value) in pinned)
        {
            Assert.True(actual.TryGetValue(name, out var current), $"{typeof(TEnum).Name}.{name} was removed or renamed.");
            Assert.True(current == value, $"{typeof(TEnum).Name}.{name} changed from {value} to {current}.");
        }
    }
}
