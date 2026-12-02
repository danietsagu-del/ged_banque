using ged_banque.Models;
using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    // Les critères de la liste d'où la sélection a été faite (mot-clé, Direction, Catégorie) : ils
    // voyagent avec la sélection à travers la page de confirmation, et nomment l'archive ZIP de
    // l'opération. Il n'y a plus de page de recherche propre à l'archivage en masse : on coche les
    // documents dans la liste de l'espace.
    public class ArchivageMasseViewModel
    {
        [Display(Name = "Mot-clé (référence ou titre)")]
        public string? MotCle { get; set; }

        [Display(Name = "Direction")]
        public Guid? DirectionId { get; set; }

        [Display(Name = "Catégorie")]
        public Guid? CategorieId { get; set; }

        [Display(Name = "Publié avant le")]
        [DataType(DataType.Date)]
        public DateTime? DatePublicationAvant { get; set; }

      
        [Display(Name = "Ancienneté minimale (jours sans nouvelle version)")]
        [Range(0, 36500, ErrorMessage = "Doit être un nombre de jours positif.")]
        public int? AncienneteJoursMinimum { get; set; }

    }

    public class DocumentArchivableViewModel
    {
        public Guid Id { get; set; }
        public string Reference { get; set; } = string.Empty;
        public string Titre { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public string Categorie { get; set; } = string.Empty;
        public DateTime DatePublication { get; set; }
        public DateTime? DateDerniereVersion { get; set; }
    }
}
