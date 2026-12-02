using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Tests.Infrastructure;

/// <summary>
/// A small dataset with one example of every kind of legacy data the plan worries about (restricted documents with
/// no direction, users without Employe, duplicate e-mails, paths outside the three spaces, accepted requests without
/// dates, over-long audit rows, stale ZIP entries...). It stands in for the anonymized production copy during
/// development and is reused by the migrations and data steps that follow.
/// </summary>
public static class LegacyDataSeeder
{
    public static async Task SeedProblemsAsync(ApplicationDbContext db)
    {
        var now = new DateTime(2026, 11, 1, 10, 0, 0);
        var direction = new Direction { Nom = "Direction des Audits", Code = "AUD" };
        var other = new Direction { Nom = "Direction Juridique", Code = "JUR" };
        var type = new TypeDocument { Nom = "Note de service", CodeReference = "NSE", Slug = "notes-de-service", Description = "x" };
        var category = new Categorie { Nom = "Autre", Description = "x", TypeDocument = type };
        db.AddRange(direction, other, type, category);

        // Healthy account with its Employe.
        var healthy = NewUser("ok@africagoldenbank.com");
        var employe = new Employe { Matricule = "EMP-0001", Nom = "A", Prenom = "B", Utilisateur = healthy, Direction = direction };
        db.AddRange(healthy, employe);

        // Orphan outside the allowed domains, without Employe.
        db.Users.Add(NewUser("orphan@gmail.com"));

        // Two accounts with the same e-mail (one group), each with an Employe (so they are not "orphans").
        var dup1 = NewUser("dup@africagoldenbank.com");
        var dup2 = NewUser("DUP@africagoldenbank.com");
        db.AddRange(dup1, dup2,
            new Employe { Matricule = "EMP-0002", Nom = "C", Prenom = "D", Utilisateur = dup1, Direction = direction },
            new Employe { Matricule = "EMP-0003", Nom = "E", Prenom = "F", Utilisateur = dup2, Direction = direction });

        // NormalizedEmail that does not match the e-mail.
        var mismatch = NewUser("mismatch@africagoldenbank.com");
        mismatch.NormalizedEmail = "SOMETHING-ELSE@AFRICAGOLDENBANK.COM";
        db.AddRange(mismatch,
            new Employe { Matricule = "EMP-0004", Nom = "G", Prenom = "H", Utilisateur = mismatch, Direction = direction });

        // Administrator without Employe.
        var adminRole = new IdentityRole("AdministrateurIT") { NormalizedName = "ADMINISTRATEURIT" };
        var admin = NewUser("admin-orphan@africagoldenbank.com");
        db.AddRange(adminRole, admin);
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = admin.Id, RoleId = adminRole.Id });

        Document NewDocument(string reference) => new()
        {
            Reference = reference, Titre = "t", DatePublication = now, Employe = employe, Direction = direction,
            Categorie = category, TypeDocument = type
        };

        // Restricted document with no authorized direction, and an invalid reference.
        var restricted = NewDocument("BAD REF/1");
        restricted.VisibleParTous = false;
        // Restricted document correctly authorized: not reported.
        var authorized = NewDocument("NSE-0001");
        authorized.VisibleParTous = false;
        authorized.DirectionsAutorisees.Add(other);

        // Archived through a mass archive (ZIP dated before the archive date of document "stale").
        var zip = new ArchiveZip
        {
            NomFichier = "ARCHIVE_NSE_2026_0001.zip", CheminFichier = "archive/ARCHIVE_NSE_2026_0001.zip",
            Annee = 2026, Numero = 1, SegmentType = "NSE", DateArchivage = now
        };
        var massArchived = NewDocument("NSE-0002");
        massArchived.Statut = StatutDocument.Archive;
        massArchived.DateArchivage = now;
        var stale = NewDocument("NSE-0003");
        stale.Statut = StatutDocument.Archive;
        stale.DateArchivage = now.AddDays(5); // archived again, alone, after the mass archive
        var single = NewDocument("NSE-0004");
        single.Statut = StatutDocument.Archive;
        single.DateArchivage = now;
        var imported = NewDocument("IMP-0001");
        imported.EstImporte = true;

        db.AddRange(restricted, authorized, massArchived, stale, single, imported, zip);
        db.EntreesArchiveZip.AddRange(
            new EntreeArchiveZip { ArchiveZip = zip, Document = massArchived, NomFichierDansZip = "a.pdf", ReferenceDocument = "NSE-0002", NumeroVersion = 1 },
            new EntreeArchiveZip { ArchiveZip = zip, Document = stale, NomFichierDansZip = "b.pdf", ReferenceDocument = "NSE-0003", NumeroVersion = 1 });

        // Paths: one version and one ZIP outside the spaces, one temporary copy outside temporaire/.
        db.Versions.Add(new VersionDocument { Document = authorized, NumeroVersion = 1, DateDebutValidite = now, CheminFichier = @"D:\ancien\fichier.pdf" });
        db.Versions.Add(new VersionDocument { Document = massArchived, NumeroVersion = 1, DateDebutValidite = now, CheminFichier = "archive/ok/x.pdf" });
        db.ArchivesZip.Add(new ArchiveZip
        {
            NomFichier = "OLD.zip", CheminFichier = @"E:\zips\OLD.zip", Annee = 2025, Numero = 1, SegmentType = "NSE", DateArchivage = now
        });
        db.DemandesAcces.Add(new DemandeAccesDocument
        {
            Document = massArchived, Demandeur = employe, DateDemande = now, Motif = "m", Numero = 1,
            Statut = StatutDemandeAcces.Acceptee, CheminFichierTemporaire = @"C:\tmp\copie.pdf"
            // no DateMiseADisposition / DateExpirationAcces: accepted without dates
        });

        // Audit row far longer than the planned columns.
        db.AuditLogs.Add(new AuditLog
        {
            DateHeure = now, Acteur = new string('a', 300), Cible = "c", Details = "d", TypeAction = TypeActionAudit.Connexion
        });

        await db.SaveChangesAsync();
    }

    public static ApplicationUser NewUser(string email) => new()
    {
        UserName = email + Guid.NewGuid().ToString("N")[..4], // unique UserName even when the e-mail is duplicated
        NormalizedUserName = (email + Guid.NewGuid().ToString("N")).ToUpperInvariant(),
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        EmailConfirmed = true,
        EstActif = true
    };
}
