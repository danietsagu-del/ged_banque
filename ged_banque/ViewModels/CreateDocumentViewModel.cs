using System.ComponentModel.DataAnnotations;
using ged_banque.Models;

namespace ged_banque.ViewModels
{
    public class CreateDocumentViewModel
    {
        [Required, Display(Name = "Titre")]
        public string Titre { get; set; } = string.Empty;

        [Required, Display(Name = "Direction")]
        public Guid DirectionId { get; set; }

        [Required, Display(Name = "Catégorie")]
        public Guid CategorieId { get; set; }

        [Required, Display(Name = "Type de document")]
        public Guid TypeDocumentId { get; set; }

        [Display(Name = "Fichier")]
        public IFormFile? Fichier { get; set; }

        /// <summary>The SHA-256 (hexadecimal) the browser computed of the chosen file; empty without JavaScript. Compared by <see cref="ged_banque.Security.ClientFingerprint"/>.</summary>
        public string? EmpreinteClient { get; set; }

        // Visibilité et contrôle d'accès 
        [Display(Name = "Visible par tous")]
        public bool VisibleParTous { get; set; } = true;

        [Display(Name = "Groupes autorisés (si non visible par tous)")]
        public List<Guid> DirectionsAutoriseesIds { get; set; } = new();

        // Listes de choix , remplies par le contrôleur avant l'affichage
        public List<Direction> DirectionsDisponibles { get; set; } = new();
        public List<Categorie> CategoriesDisponibles { get; set; } = new();
        public List<TypeDocument> TypesDisponibles { get; set; } = new();

        public bool TypeVerrouille { get; set; }
        
        /// <summary>An editor publishes for their own direction only: the field is shown but not editable.</summary>
        public bool DirectionVerrouillee { get; set; }
        public string? TypeNomAffiche { get; set; }
        public string TitreFormulaire { get; set; } = "Publier un document";
    }
}