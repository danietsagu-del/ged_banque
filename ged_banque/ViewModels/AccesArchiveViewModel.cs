using System.ComponentModel.DataAnnotations;
using ged_banque.Models.Enums;

namespace ged_banque.ViewModels
{
    // Popup affichée quand un Agent Bancaire clique sur "Voir" un document archivé.
    public class AccesArchiveViewModel
    {
        public Guid DocumentId { get; set; }
        public string Reference { get; set; } = string.Empty;
        public string Titre { get; set; } = string.Empty;

      
        public DemandeAccesResumeViewModel? DemandeExistante { get; set; }

        /// <summary>Set when an accepted request is still inside its availability period: only the extracted copy is offered.</summary>
        public Guid? CopieDemandeId { get; set; }
        public DateTime? DateExpirationAcces { get; set; }

        [Required(ErrorMessage = "Merci d'indiquer le motif de votre demande.")]
        [Display(Name = "Motif de la demande")]
        [StringLength(500)]
        public string Motif { get; set; } = string.Empty;
    }

    public class DemandeAccesResumeViewModel
    {
        public StatutDemandeAcces Statut { get; set; }
        public DateTime DateDemande { get; set; }
        public string Motif { get; set; } = string.Empty;
    }
}
