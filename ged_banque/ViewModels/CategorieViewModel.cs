using System.ComponentModel.DataAnnotations;
using ged_banque.Models;

namespace ged_banque.ViewModels
{
    public class CategorieViewModel
    {
        public Guid Id { get; set; }

        [Required, Display(Name = "Nom")]
        public string Nom { get; set; } = string.Empty;

        [Required, Display(Name = "Type de document")]
        public Guid TypeDocumentId { get; set; }

        [Display(Name = "Description")]
        // Optional: a non-nullable string would be implicitly required by model binding, and the form blocked silently.
        public string? Description { get; set; }

        public string? TypeNomAffiche { get; set; }
        public List<TypeDocument> TypesDisponibles { get; set; } = new();
    }
}