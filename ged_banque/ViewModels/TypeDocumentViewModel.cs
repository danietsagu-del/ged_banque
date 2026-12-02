using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class TypeDocumentViewModel
    {
        public Guid Id { get; set; }

        [Required, Display(Name = "Nom")]
        public string Nom { get; set; } = string.Empty;

        [Required(ErrorMessage = "Le code de référence est obligatoire.")]
        [Display(Name = "Code de référence")]
        [StringLength(10, MinimumLength = 2, ErrorMessage = "Le code doit contenir entre 2 et 10 caractères.")]
        [RegularExpression(@"^[A-Za-z0-9]+$", ErrorMessage = "Lettres et chiffres uniquement, sans espace ni tiret.")]
        public string CodeReference { get; set; } = string.Empty;

        [Display(Name = "Description")]
        // Optional (see CategorieViewModel.Description).
        public string? Description { get; set; }

        [Display(Name = "Créer un espace dédié dans le menu")]
        public bool EstEspaceDedie { get; set; } = true;

        [Display(Name = "Géré par le service RH (importation, publication et nouvelles versions)")]
        public bool ManagedByHumanResources { get; set; }

        [Display(Name = "Libellé au pluriel")]
        [StringLength(80)]
        public string? LibellePluriel { get; set; }

        [Display(Name = "Libellé du bouton de publication")]
        [StringLength(80)]
        public string? LibelleCreation { get; set; }

        [Display(Name = "Icône du menu")]
        [StringLength(60)]
        public string? Icone { get; set; }

        // Affiché en lecture seule sur le formulaire de modification : l'adresse de
        // l'espace, pour que l'administrateur sache ce qui sera publié.
        public string? Slug { get; set; }
    }
}

