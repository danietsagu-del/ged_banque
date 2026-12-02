using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class PublierVersionViewModel
    {
        public Guid DocumentId { get; set; }

        // Affichage seul, pour que l'Éditeur sache sur quel document il travaille
        public string Reference { get; set; } = string.Empty;
        public string Titre { get; set; } = string.Empty;
        public int NumeroVersionActuelle { get; set; }

        [Required(ErrorMessage = "Un fichier est obligatoire pour publier une nouvelle version.")]
        [Display(Name = "Nouveau fichier")]
        public IFormFile? Fichier { get; set; }

        /// <summary>The SHA-256 (hexadecimal) the browser computed of the chosen file; empty without JavaScript. Compared by <see cref="ged_banque.Security.ClientFingerprint"/>.</summary>
        public string? EmpreinteClient { get; set; }
    }
}
