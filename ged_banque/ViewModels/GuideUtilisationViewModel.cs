using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class GuideUtilisationViewModel
    {
        public Guid Id { get; set; }

        [Required(ErrorMessage = "Le titre est obligatoire."), Display(Name = "Titre")]
        public string Titre { get; set; } = string.Empty;

        [Display(Name = "Description")]
        public string Description { get; set; } = string.Empty;

        [Display(Name = "Fichier du guide")]
        public IFormFile? Fichier { get; set; }

        public string? NomFichierActuel { get; set; }
    }
}
