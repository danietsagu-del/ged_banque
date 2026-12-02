using ged_banque.Models.Enums;

namespace ged_banque.ViewModels
{
    public class DemandeAccesListItemViewModel
    {
        public Guid Id { get; set; }
        public Guid DocumentId { get; set; }
        public string DocumentReference { get; set; } = string.Empty;
        public string DocumentTitre { get; set; } = string.Empty;
        public string Demandeur { get; set; } = string.Empty;
        public string DemandeurDirection { get; set; } = string.Empty;
        public DateTime DateDemande { get; set; }
        public string Motif { get; set; } = string.Empty;
        public StatutDemandeAcces Statut { get; set; }
        public DateTime? DateTraitement { get; set; }
        public string? TraitePar { get; set; }

        // Traçabilité de la récupération automatique : le numéro de la demande nomme le
        // dossier d'extraction (Temporaire/Demande_125), l'archive et le nom du fichier
        // disent d'où vient la copie mise à disposition du demandeur.
        public int Numero { get; set; }
        public string? NomArchiveZip { get; set; }
        public string? NomFichierDansZip { get; set; }
        public DateTime? DateExtraction { get; set; }
        public DateTime? DateMiseADisposition { get; set; }
        public DateTime? DateExpirationAcces { get; set; }
        public DateTime? DateSuppressionCopie { get; set; }

        /// <summary>Why "Accepter" is unavailable for a pending request (null = available).</summary>
        public string? RaisonNonAcceptable { get; set; }
    }
}