using ged_banque.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Data
{
   
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
    {
        private readonly TimeProvider _time;

        // TimeProvider is optional so that design-time tools and tests can still build the context directly.
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options, TimeProvider? timeProvider = null) : base(options)
        {
            _time = timeProvider ?? TimeProvider.System;
        }

        public DbSet<Employe> Employes => Set<Employe>();
        public DbSet<Direction> Directions => Set<Direction>();
        public DbSet<Categorie> Categories => Set<Categorie>();
        public DbSet<TypeDocument> TypesDocument => Set<TypeDocument>();
        public DbSet<Document> Documents => Set<Document>();
        public DbSet<VersionDocument> Versions => Set<VersionDocument>();
        public DbSet<AnomalieLog> AnomaliesLog => Set<AnomalieLog>();
        public DbSet<GuideUtilisation> GuidesUtilisation => Set<GuideUtilisation>();
        public DbSet<DemandeAccesDocument> DemandesAcces => Set<DemandeAccesDocument>();
        public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
        public DbSet<ArchiveZip> ArchivesZip => Set<ArchiveZip>();
        public DbSet<EntreeArchiveZip> EntreesArchiveZip => Set<EntreeArchiveZip>();
        public DbSet<Notification> Notifications => Set<Notification>();
        public DbSet<CourrielSortant> CourrielsSortants => Set<CourrielSortant>();
        public DbSet<PublicationAnnouncement> PublicationAnnouncements => Set<PublicationAnnouncement>();


        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

          
            modelBuilder.Entity<Employe>()
                .HasOne(e => e.Utilisateur)
                .WithOne(u => u.Employe)
                .HasForeignKey<Employe>(e => e.UtilisateurId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Employe>()
                .HasIndex(e => e.UtilisateurId)
                .IsUnique(); 

            // Contraintes d'unicité métier
            modelBuilder.Entity<Employe>()
                .HasIndex(e => e.Matricule)
                .IsUnique();

            modelBuilder.Entity<Document>()
                .HasIndex(d => d.Reference)
                .IsUnique();

            modelBuilder.Entity<TypeDocument>()
                .Property(t => t.CodeReference)
                .HasMaxLength(10)
                .IsRequired();

            modelBuilder.Entity<TypeDocument>()
                .HasIndex(t => t.CodeReference)
                .IsUnique();

            // Le slug identifie l'espace dans l'URL : il doit être unique.
            modelBuilder.Entity<TypeDocument>()
                .Property(t => t.Slug)
                .HasMaxLength(80)
                .IsRequired();

            modelBuilder.Entity<TypeDocument>()
                .HasIndex(t => t.Slug)
                .IsUnique();

            modelBuilder.Entity<Employe>()
                .HasOne(e => e.CreePar)
                .WithMany()
                .HasForeignKey(e => e.CreeParEmployeId)
                .OnDelete(DeleteBehavior.Restrict);

            // On ne veut jamais qu'une suppression de Direction entraîne la suppression
      
            modelBuilder.Entity<Employe>()
                .HasOne(e => e.Direction)
                .WithMany(d => d.Employes)
                .HasForeignKey(e => e.DirectionId)
                .OnDelete(DeleteBehavior.Restrict);
            //  jamais de suppression en cascade d'un Document
            
            modelBuilder.Entity<Document>()
                .HasOne(d => d.Employe)
                .WithMany(e => e.DocumentsPublies)
                .HasForeignKey(d => d.EmployeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<GuideUtilisation>()
              .HasOne(g => g.PubliePar)
              .WithMany()
              .HasForeignKey(g => g.PublieParId)
              .OnDelete(DeleteBehavior.Restrict);


            // Demandes de consultation d'un document archivé
            modelBuilder.Entity<DemandeAccesDocument>()
                .HasOne(da => da.Document)
                .WithMany()
                .HasForeignKey(da => da.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<DemandeAccesDocument>()
                .HasOne(da => da.Demandeur)
                .WithMany()
                .HasForeignKey(da => da.DemandeurId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<DemandeAccesDocument>()
                .HasOne(da => da.TraitePar)
                .WithMany()
                .HasForeignKey(da => da.TraiteParId)
                .OnDelete(DeleteBehavior.Restrict);
            // Copie temporaire extraite pour une demande acceptée
            modelBuilder.Entity<DemandeAccesDocument>()
                .HasOne(da => da.ArchiveZip)
                .WithMany()
                .HasForeignKey(da => da.ArchiveZipId)
                .OnDelete(DeleteBehavior.Restrict);

            // Numéro lisible unique : c'est lui qui nomme le dossier d'extraction, deux
            // demandes ne peuvent donc jamais partager le même dossier temporaire.
            modelBuilder.Entity<DemandeAccesDocument>()
                .HasIndex(da => da.Numero)
                .IsUnique();

            // Statut is a concurrency token: two administrators deciding the same request at once, only one wins.
            modelBuilder.Entity<DemandeAccesDocument>().Property(da => da.Statut).IsConcurrencyToken();

            // At most ONE pending request per document and requester (the application checks first; this index
            // is the guarantee under concurrency). Statut 0 = EnAttente.
            modelBuilder.Entity<DemandeAccesDocument>()
                .HasIndex(da => new { da.DocumentId, da.DemandeurId })
                .HasFilter("[Statut] = 0")
                .IsUnique()
                .HasDatabaseName("IX_DemandesAcces_DocumentId_DemandeurId_Pending");

            // The filtered index above does not cover finished requests: keep the plain index on the foreign key.
            modelBuilder.Entity<DemandeAccesDocument>()
                .HasIndex(da => da.DocumentId);

            // Notifications internes
            modelBuilder.Entity<Notification>()
                .HasOne(n => n.Destinataire)
                .WithMany()
                .HasForeignKey(n => n.DestinataireId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Notification>()
                .HasOne(n => n.DemandeAcces)
                .WithMany()
                .HasForeignKey(n => n.DemandeAccesId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Notification>()
                .HasOne(n => n.Document)
                .WithMany()
                .HasForeignKey(n => n.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            // Toutes les lectures filtrent sur le destinataire (et souvent sur EstLue) :
            // c'est l'index qui porte cet accès.
            modelBuilder.Entity<Notification>()
                .HasIndex(n => new { n.DestinataireId, n.EstLue });

            // File des courriels sortants
            modelBuilder.Entity<CourrielSortant>()
                .HasOne(c => c.Notification)
                .WithMany()
                .HasForeignKey(c => c.NotificationId)
                .OnDelete(DeleteBehavior.Restrict);

            // E-mail announcement of a published version: one per version (the unique index stops a double send).
            modelBuilder.Entity<PublicationAnnouncement>(entity =>
            {
                entity.HasOne(a => a.Document).WithMany().HasForeignKey(a => a.DocumentId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(a => a.VersionDocument).WithMany().HasForeignKey(a => a.VersionDocumentId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(a => a.SentByEmploye).WithMany().HasForeignKey(a => a.SentByEmployeId).OnDelete(DeleteBehavior.Restrict);
                entity.HasIndex(a => a.VersionDocumentId).IsUnique();
                entity.Property(a => a.Subject).HasMaxLength(200);
                entity.Property(a => a.Body).HasMaxLength(5000);
                entity.Property(a => a.Recipients).HasMaxLength(13000); // 50 addresses of 254 characters at most
            });

            // Index de la file : c'est exactement le filtre de réservation d'un lot.
            modelBuilder.Entity<CourrielSortant>()
                .HasIndex(c => new { c.Statut, c.DateProchaineTentative });

            // Journal d'audit
            modelBuilder.Entity<AuditLog>()
                .HasOne(a => a.Employe)
                .WithMany()
                .HasForeignKey(a => a.EmployeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AuditLog>()
                .HasOne(a => a.Document)
                .WithMany()
                .HasForeignKey(a => a.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            // Actor and target are bounded (the service truncates at 256 when writing; 1024 leaves room for
            // existing rows, which are never truncated: the migration refuses to run if one is longer).
            // Details stays nvarchar(max).
            modelBuilder.Entity<AuditLog>()
                .Property(a => a.Acteur)
                .HasMaxLength(1024);

            modelBuilder.Entity<AuditLog>()
                .Property(a => a.Cible)
                .HasMaxLength(1024);

            modelBuilder.Entity<Document>()
                .HasOne(d => d.Direction)
                .WithMany(dir => dir.Documents)
                .HasForeignKey(d => d.DirectionId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Categorie>()
                .HasOne(c => c.TypeDocument)
                .WithMany(t => t.Categories)
                .HasForeignKey(c => c.TypeDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Document>()
                .HasOne(d => d.Categorie)
                .WithMany(c => c.Documents)
                .HasForeignKey(d => d.CategorieId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Document>()
                .HasOne(d => d.TypeDocument)
                .WithMany(t => t.Documents)
                .HasForeignKey(d => d.TypeDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Document>()
                .HasOne(d => d.Direction)
                .WithMany(dir => dir.Documents)
                .HasForeignKey(d => d.DirectionId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Categorie>()
                .HasOne(c => c.TypeDocument)
                .WithMany(t => t.Categories)
                .HasForeignKey(c => c.TypeDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Document>()
                .HasOne(d => d.Categorie)
                .WithMany(c => c.Documents)
                .HasForeignKey(d => d.CategorieId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<Document>()
                .HasOne(d => d.TypeDocument)
                .WithMany(t => t.Documents)
                .HasForeignKey(d => d.TypeDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            // On ne supprime jamais un historique en cascade
            modelBuilder.Entity<VersionDocument>()
                .HasOne(v => v.Document)
                .WithMany(d => d.Versions)
                .HasForeignKey(v => v.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AnomalieLog>()
                .HasOne(a => a.Document)
                .WithMany(d => d.Anomalies)
                .HasForeignKey(a => a.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<AnomalieLog>()
                .HasOne(a => a.Employe)
                .WithMany(e => e.AnomaliesDeclenchees)
                .HasForeignKey(a => a.EmployeId)
                .OnDelete(DeleteBehavior.Restrict);

            // Archives ZIP d'archivage en masse

            modelBuilder.Entity<ArchiveZip>()
                .Property(a => a.NomFichier)
                .HasMaxLength(200)
                .IsRequired();

            // Deux garde-fous contre les doublons de nomenclature : le nom complet du
            // fichier, et le couple (année, numéro) qui le compose.
            modelBuilder.Entity<ArchiveZip>()
                .HasIndex(a => a.NomFichier)
                .IsUnique();

            modelBuilder.Entity<ArchiveZip>()
                .HasIndex(a => new { a.Annee, a.Numero })
                .IsUnique();

            modelBuilder.Entity<ArchiveZip>()
                .HasOne(a => a.TypeDocument)
                .WithMany()
                .HasForeignKey(a => a.TypeDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ArchiveZip>()
                .HasOne(a => a.CreePar)
                .WithMany()
                .HasForeignKey(a => a.CreeParId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<EntreeArchiveZip>()
                .HasOne(e => e.ArchiveZip)
                .WithMany(a => a.Entrees)
                .HasForeignKey(e => e.ArchiveZipId)
                .OnDelete(DeleteBehavior.Cascade); // le contenu n'a pas de sens sans son ZIP

            modelBuilder.Entity<EntreeArchiveZip>()
                .HasOne(e => e.Document)
                .WithMany()
                .HasForeignKey(e => e.DocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<EntreeArchiveZip>()
                .HasOne(e => e.Version)
                .WithMany()
                .HasForeignKey(e => e.VersionDocumentId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<EntreeArchiveZip>()
                .Property(e => e.NomFichierDansZip)
                .HasMaxLength(300)
                .IsRequired();

            // Un même nom de fichier ne peut pas apparaître deux fois dans le même ZIP.
            modelBuilder.Entity<EntreeArchiveZip>()
                .HasIndex(e => new { e.ArchiveZipId, e.NomFichierDansZip })
                .IsUnique();

            // Retrouver automatiquement un document (et donc son ZIP) par son identifiant.
            modelBuilder.Entity<EntreeArchiveZip>()
                .HasIndex(e => e.DocumentId);

            // Visibilité par groupe 

          
            // One account per e-mail address: the Identity index on NormalizedEmail becomes unique (rows without an
            // address are ignored). The migration checks the data first and stops with a readable message.
            modelBuilder.Entity<ApplicationUser>()
                .HasIndex(u => u.NormalizedEmail)
                .HasDatabaseName("EmailIndex")
                .IsUnique()
                .HasFilter("[NormalizedEmail] IS NOT NULL");

            // Reference data (plan item 2.2): unique codes and names, bounded lengths.
            modelBuilder.Entity<Direction>().Property(d => d.Code).HasMaxLength(20);
            modelBuilder.Entity<Direction>().Property(d => d.Nom).HasMaxLength(200);
            modelBuilder.Entity<Direction>().HasIndex(d => d.Code).IsUnique();
            modelBuilder.Entity<TypeDocument>().Property(t => t.Nom).HasMaxLength(100);
            modelBuilder.Entity<TypeDocument>().HasIndex(t => t.Nom).IsUnique();

            // Indexes of the queries run on every page or every minute (the layout counters, the audit journal, the purge of e-mail bodies).
            modelBuilder.Entity<AnomalieLog>().HasIndex(a => a.EstResolue);
            modelBuilder.Entity<DemandeAccesDocument>().HasIndex(d => d.Statut);
            modelBuilder.Entity<AuditLog>().HasIndex(a => a.DateHeure);
            modelBuilder.Entity<CourrielSortant>().HasIndex(c => c.CorpsExpireLe);

            // The e-mails of an announcement (restrict: an announcement is never deleted while its e-mails exist).
            modelBuilder.Entity<CourrielSortant>()
                .HasOne(c => c.PublicationAnnouncement)
                .WithMany()
                .HasForeignKey(c => c.PublicationAnnouncementId)
                .OnDelete(DeleteBehavior.Restrict);
            modelBuilder.Entity<CourrielSortant>().HasIndex(c => c.PublicationAnnouncementId);
            modelBuilder.Entity<Categorie>().Property(c => c.Nom).HasMaxLength(150);
            modelBuilder.Entity<Categorie>().HasIndex(c => new { c.TypeDocumentId, c.Nom }).IsUnique();

            // Document integrity (plan item 2.1).
            modelBuilder.Entity<Document>().Property(d => d.RowVersion).IsRowVersion();
            modelBuilder.Entity<VersionDocument>().Property(v => v.Sha256).HasMaxLength(64).IsFixedLength();
            modelBuilder.Entity<ArchiveZip>().Property(z => z.Sha256).HasMaxLength(64).IsFixedLength();
            modelBuilder.Entity<VersionDocument>().HasIndex(v => new { v.DocumentId, v.NumeroVersion }).IsUnique();
            modelBuilder.Entity<VersionDocument>().HasIndex(v => v.DocumentId).HasFilter("[EstActive] = 1").IsUnique()
                .HasDatabaseName("IX_Versions_DocumentId_Active");

            // SHA-256 of the password setup token, in hexadecimal (never the token itself).
            modelBuilder.Entity<ApplicationUser>()
                .Property(u => u.SetupLinkTokenHash)
                .HasMaxLength(64);

            // The join table keeps its name and columns. A direction cannot disappear while it is referenced by
            // a document restriction (Restrict); deleting a document removes its restriction rows (Cascade).
            modelBuilder.Entity<Document>()
                .HasMany(d => d.DirectionsAutorisees)
                .WithMany(dir => dir.DocumentsAutorises)
                .UsingEntity<Dictionary<string, object>>(
                    "DocumentDirectionAcces",
                    right => right.HasOne<Direction>().WithMany()
                        .HasForeignKey("DirectionsAutoriseesId").OnDelete(DeleteBehavior.Restrict),
                    left => left.HasOne<Document>().WithMany()
                        .HasForeignKey("DocumentsAutorisesId").OnDelete(DeleteBehavior.Cascade));

            
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                if (typeof(BaseEntity).IsAssignableFrom(entityType.ClrType))
                {
                    modelBuilder.Entity(entityType.ClrType)
                        .Property(nameof(BaseEntity.Id))
                        .ValueGeneratedNever();
                }
            }
        }

      
        // Auto-remplissage de BaseEntity.DateCreation / DateDerniereMAJ
      
        public override int SaveChanges()
        {
            AppliquerHorodatage();
            return base.SaveChanges();
        }

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            AppliquerHorodatage();
            return base.SaveChangesAsync(cancellationToken);
        }

        private void AppliquerHorodatage()
        {
            foreach (var entry in ChangeTracker.Entries<BaseEntity>())
            {
                if (entry.State == EntityState.Added)
                    entry.Entity.DateCreation = _time.GetLocalNow().DateTime;
                else if (entry.State == EntityState.Modified)
                    entry.Entity.DateDerniereMAJ = _time.GetLocalNow().DateTime;
            }
        }
    }
}