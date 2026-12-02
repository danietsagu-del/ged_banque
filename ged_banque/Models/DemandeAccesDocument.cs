using ged_banque.Models.Enums;

namespace ged_banque.Models
{
    // Demande de consultation d'un document ARCHIVÉ, soumise par un Agent Bancaire.
  
    public class DemandeAccesDocument : BaseEntity
    {
        public Guid DocumentId { get; set; }
        public Document Document { get; set; } = null!;

        public Guid DemandeurId { get; set; }
        public Employe Demandeur { get; set; } = null!;

        public DateTime DateDemande { get; set; }

        public string Motif { get; set; } = string.Empty;

        public StatutDemandeAcces Statut { get; set; } = StatutDemandeAcces.EnAttente;

        public DateTime? DateTraitement { get; set; }

        // L'Administrateur qui a accepté/refusé la demande.
        public Guid? TraiteParId { get; set; }
        public Employe? TraitePar { get; set; }

    
        public bool NotificationLue { get; set; } = false;

        // Motif saisi par l'administrateur lors d'un refus ou d'une révocation. Repris tel
        // quel dans la notification et le courriel envoyés au demandeur.
        public string? MotifDecision { get; set; }

        // Numéro lisible de la demande (Demande_125). Il nomme le dossier d'extraction
        // temporaire et sert de repère dans les échanges avec les utilisateurs.
        public int Numero { get; set; }

        // --- Récupération temporaire du document archivé ---------------------------------
        // Renseignés à l'acceptation : l'application retrouve seule le ZIP puis en extrait
        // le seul fichier concerné. L'utilisateur ne voit jamais le serveur de fichiers.

        // ZIP d'où provient la copie. Null si le document a été archivé à l'unité (donc
        // sans ZIP) : la copie est alors prise directement dans l'espace Archives.
        public Guid? ArchiveZipId { get; set; }
        public ArchiveZip? ArchiveZip { get; set; }

        // Nom du fichier à l'intérieur du ZIP (ex: PRO-0046.pdf).
        public string? NomFichierDansZip { get; set; }

        // Chemin LOGIQUE de la copie extraite (ex: temporaire/Demande_125/PRO-0046.pdf).
        // Jamais exposé à l'utilisateur : il ne sert qu'au service de stockage.
        public string? CheminFichierTemporaire { get; set; }

        // Moment de l'extraction physique du fichier. Une ré-extraction (dossier temporaire
        // purgé) le met à jour SANS prolonger l'accès : seule DateExpirationAcces fait foi.
        public DateTime? DateExtraction { get; set; }

        // --- Durée de mise à disposition -------------------------------------------------
        // La copie temporaire n'est accessible qu'entre ces deux dates. Passée l'expiration,
        // le fichier est supprimé automatiquement ; la demande, elle, reste en base pour la
        // traçabilité, et le ZIP d'origine n'est jamais touché.
        public DateTime? DateMiseADisposition { get; set; }
        public DateTime? DateExpirationAcces { get; set; }

        // Horodatage de la purge, conservé comme preuve que la copie n'existe plus.
        public DateTime? DateSuppressionCopie { get; set; }

        // Vrai tant que la copie temporaire est réellement consultable.
        public bool AccesTemporaireValide(DateTime maintenant)
            => Statut == Enums.StatutDemandeAcces.Acceptee
               && DateExpirationAcces.HasValue
               && DateExpirationAcces.Value > maintenant;
    }
}
