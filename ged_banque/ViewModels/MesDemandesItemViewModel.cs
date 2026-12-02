using ged_banque.Models.Enums;

namespace ged_banque.ViewModels
{
    
    public class MesDemandesItemViewModel
    {
        public Guid DemandeId { get; set; }
        public int Numero { get; set; }
        public Guid DocumentId { get; set; }
        public string DocumentReference { get; set; } = string.Empty;
        public string DocumentTitre { get; set; } = string.Empty;
        /// <summary>False when the document became blocked or inactive: its title is then withheld.</summary>
        public bool DocumentAccessible { get; set; } = true;
        public DateTime DateDemande { get; set; }
        public string Motif { get; set; } = string.Empty;
        public StatutDemandeAcces Statut { get; set; }
        public DateTime? DateTraitement { get; set; }
        public string? TraitePar { get; set; }

        // Traçabilité de la récupération : archive d'origine et nom du fichier extrait.
        public string? NomArchiveZip { get; set; }
        public string? NomFichierDansZip { get; set; }
        public bool CopieDisponible { get; set; }
        public bool AccesExpire { get; set; }
        public DateTime? DateMiseADisposition { get; set; }
        public DateTime? DateExpirationAcces { get; set; }
    }
}