namespace ged_banque.Models.Enums
{
    // Nature de l'événement journalisé dans l'AuditLog. 
    public enum TypeActionAudit
    {
        Connexion,
        ConnexionEchouee,
        Deconnexion,
        CreationDocument,
        PublicationVersion,
        ArchivageDocument,
        ArchivageMasse,
        DesarchivageDocument,
        BlocageDocument,
        DeblocageDocument,
        ConsultationDocument,
        TelechargementDocument,
        DemandeAccesSoumise,
        DemandeAccesAcceptee,
        DemandeAccesRefusee,
        DemandeAccesRevoquee,
        ImportationDocuments,

        // Extraction de la liste des documents vers un tableur : c'est une sortie de
        // données en masse, elle doit laisser une trace au même titre qu'un téléchargement.
        ExportationListe,

        // Appended by plan item 1.pre (existing values above never change).
        AccountCreated,
        AccountUpdated,
        PasswordChanged,
        PasswordResetSent,
        PasswordResetCompleted,
        AccountDeactivated,
        AccountReactivated,
        AccountUnlocked,
        MfaEnrolled,
        MfaReset,
        BreakGlassUsed,
        DirectionCreated,
        DirectionUpdated,
        DirectionDeleted,
        DocumentTypeCreated,
        DocumentTypeUpdated,
        DocumentTypeDeleted,
        CategoryCreated,
        CategoryUpdated,
        CategoryDeleted,
        RequestAutoClosed,
        StorageRepaired,
        PublicationAnnounced,
        // An administrator looked at a report of the compliance page (the export of a report is an ExportationListe line).
        ComplianceReportViewed = 45
    }
}
