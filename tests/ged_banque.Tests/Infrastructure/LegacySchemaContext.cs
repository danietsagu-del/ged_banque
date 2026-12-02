using ged_banque.Data;
using ged_banque.Models;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Tests.Infrastructure;

/// <summary>
/// The application model WITHOUT the columns added by the most recent migrations, for tests that insert rows into a database
/// that is deliberately NOT at the head (migration tests, the preflight report). Used for seeding only: migrating is always
/// done with the real context.
/// </summary>
public sealed class LegacySchemaContext(DbContextOptions<ApplicationDbContext> options) : ApplicationDbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Document>().Ignore(d => d.RowVersion).Ignore(d => d.ArchivedVia).Ignore(d => d.LastPublishedAt);
        modelBuilder.Entity<VersionDocument>().Ignore(v => v.Sha256).Ignore(v => v.SizeBytes);
        modelBuilder.Entity<ArchiveZip>().Ignore(z => z.Sha256);
        modelBuilder.Entity<ApplicationUser>().Ignore(u => u.LockoutCount);
        modelBuilder.Entity<ApplicationUser>().Ignore(u => u.InitialPasswordExpiresAt).Ignore(u => u.InitialPasswordHash);
        modelBuilder.Entity<CourrielSortant>().Ignore(c => c.PublicationAnnouncement).Ignore(c => c.PublicationAnnouncementId);
        modelBuilder.Entity<TypeDocument>().Ignore(t => t.ManagedByHumanResources);
    }

    public static LegacySchemaContext Open(string connectionString) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connectionString).Options);
}
