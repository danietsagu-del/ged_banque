using ged_banque.Models.Enums;

namespace ged_banque.Services;

/// <summary>The French label of an audit action: the one source of the audit log page and of the compliance reports.</summary>
public static class AuditLabels
{
    public static string For(TypeActionAudit type) => type switch
    {
        TypeActionAudit.Connexion => "Connexion",
        TypeActionAudit.ConnexionEchouee => "Connexion échouée",
        TypeActionAudit.Deconnexion => "Déconnexion",
        TypeActionAudit.CreationDocument => "Création de document",
        TypeActionAudit.PublicationVersion => "Publication de version",
        TypeActionAudit.ArchivageDocument => "Archivage",
        TypeActionAudit.ArchivageMasse => "Archivage en masse",
        TypeActionAudit.DesarchivageDocument => "Réactivation",
        TypeActionAudit.BlocageDocument => "Blocage",
        TypeActionAudit.DeblocageDocument => "Déblocage",
        TypeActionAudit.ConsultationDocument => "Consultation",
        TypeActionAudit.TelechargementDocument => "Téléchargement",
        TypeActionAudit.DemandeAccesSoumise => "Demande d'accès soumise",
        TypeActionAudit.DemandeAccesAcceptee => "Demande d'accès acceptée",
        TypeActionAudit.DemandeAccesRefusee => "Demande d'accès refusée",
        TypeActionAudit.DemandeAccesRevoquee => "Accès révoqué",
        TypeActionAudit.ImportationDocuments => "Importation de documents",
        TypeActionAudit.ExportationListe => "Exportation de la liste",
        TypeActionAudit.ComplianceReportViewed => "Consultation d'un rapport de conformité",
        TypeActionAudit.AccountCreated => "Compte créé",
        TypeActionAudit.AccountUpdated => "Compte modifié",
        TypeActionAudit.PasswordChanged => "Mot de passe modifié",
        TypeActionAudit.PasswordResetSent => "Lien de mot de passe envoyé",
        TypeActionAudit.PasswordResetCompleted => "Mot de passe défini",
        TypeActionAudit.AccountDeactivated => "Compte désactivé",
        TypeActionAudit.AccountReactivated => "Compte réactivé",
        TypeActionAudit.AccountUnlocked => "Compte déverrouillé",
        TypeActionAudit.MfaEnrolled => "Double authentification activée ou codes renouvelés",
        TypeActionAudit.MfaReset => "Double authentification réinitialisée",
        TypeActionAudit.BreakGlassUsed => "Accès d'urgence utilisé",
        TypeActionAudit.DirectionCreated => "Direction créée",
        TypeActionAudit.DirectionUpdated => "Direction modifiée",
        TypeActionAudit.DirectionDeleted => "Direction supprimée",
        TypeActionAudit.DocumentTypeCreated => "Type de document créé",
        TypeActionAudit.DocumentTypeUpdated => "Type de document modifié",
        TypeActionAudit.DocumentTypeDeleted => "Type de document supprimé",
        TypeActionAudit.CategoryCreated => "Catégorie créée",
        TypeActionAudit.CategoryUpdated => "Catégorie modifiée",
        TypeActionAudit.CategoryDeleted => "Catégorie supprimée",
        TypeActionAudit.RequestAutoClosed => "Demande d'accès fermée automatiquement",
        TypeActionAudit.StorageRepaired => "Stockage réparé",
        TypeActionAudit.PublicationAnnounced => "Publication annoncée par e-mail",
        // Only a value added later and not labelled yet reaches this line: the test of every value keeps it from happening.
        _ => type.ToString()
    };
}
