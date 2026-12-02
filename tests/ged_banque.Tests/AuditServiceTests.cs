using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.pre, PR 2: bounded audit text and the audit copy kept outside the database.</summary>
[Collection(GedCollection.Name)]
public sealed class AuditServiceTests(GedFixture fixture)
{
    private async Task<Guid> AuditAsync(Func<IAuditService, Task> write, Func<ged_banque.Models.AuditLog, bool> find)
    {
        using var scope = fixture.Services.CreateScope();
        await write(scope.ServiceProvider.GetRequiredService<IAuditService>());
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return (await db.AuditLogs.AsNoTracking().ToListAsync()).Single(find).Id;
    }

    [Fact]
    public async Task Long_text_is_truncated_with_a_marker_when_written()
    {
        var marker = Guid.NewGuid().ToString("N");
        var id = await AuditAsync(
            audit => audit.JournaliserTentativeAsync(marker + new string('a', 5000), TypeActionAudit.ConnexionEchouee, marker + new string('d', 9000)),
            row => row.Acteur.StartsWith(marker));

        using var scope = fixture.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AuditLogs.AsNoTracking().SingleAsync(a => a.Id == id);

        Assert.Equal(AuditText.ActorMaxLength, row.Acteur.Length);
        Assert.Equal(AuditText.TargetMaxLength, row.Cible.Length);
        Assert.Equal(AuditText.DetailsMaxLength, row.Details.Length);
        Assert.EndsWith(AuditText.Marker, row.Acteur);
        Assert.EndsWith(AuditText.Marker, row.Details);
    }

    [Fact]
    public void Short_text_is_left_untouched_and_null_becomes_empty()
    {
        Assert.Equal("abc", AuditText.Truncate("abc", 256));
        Assert.Equal(new string('x', 256), AuditText.Truncate(new string('x', 256), 256));
        Assert.Equal(string.Empty, AuditText.Truncate(null, 256));
    }

    [Fact]
    public async Task An_important_event_is_also_written_to_the_copy_outside_the_database_with_its_row_id()
    {
        var target = "role-change-" + Guid.NewGuid().ToString("N");
        var id = await AuditAsync(
            audit => audit.JournaliserAsync((ged_banque.Models.Employe?)null, TypeActionAudit.AccountUpdated, target, "Rôle modifié."),
            row => row.Cible == target);

        var lines = ReadMirrorLines();
        var line = Assert.Single(lines, l => l.Contains(target));
        Assert.Contains(id.ToString(), line);
        Assert.Contains("AccountUpdated", line);
        Assert.Contains("\"Persisted\":true", line);
    }

    [Fact]
    public async Task Sign_in_events_are_not_copied_outside_the_database()
    {
        var target = "not-mirrored-" + Guid.NewGuid().ToString("N");
        await AuditAsync(
            audit => audit.JournaliserTentativeAsync(target, TypeActionAudit.ConnexionEchouee, "x"),
            row => row.Cible == target);

        Assert.DoesNotContain(ReadMirrorLines(), l => l.Contains(target));
    }

    private List<string> ReadMirrorLines()
    {
        var lines = new List<string>();
        if (!Directory.Exists(fixture.AuditMirrorFolder)) return lines;

        foreach (var file in Directory.EnumerateFiles(fixture.AuditMirrorFolder, "audit-*.json"))
        {
            // The writer keeps the file open (shared): read it without locking it.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) is not null) lines.Add(line);
        }
        return lines;
    }
}
