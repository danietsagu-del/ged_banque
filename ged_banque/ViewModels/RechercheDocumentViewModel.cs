using ged_banque.Models;
using System.ComponentModel.DataAnnotations;
using ged_banque.Services;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace ged_banque.ViewModels
{
    public class RechercheDocumentViewModel
    {
        [Display(Name = "Mot-clé (référence ou titre)")]
        public string? MotCle { get; set; }

        [Display(Name = "Direction")]
        public Guid? DirectionId { get; set; }

        [Display(Name = "Catégorie")]
        public Guid? CategorieId { get; set; }

        [Display(Name = "Version en vigueur à la date du")]
        [DataType(DataType.Date)]
        public DateTime? DateReference { get; set; }

        /// <summary>
        /// False (the default): the list shows the documents ONLINE only. True: the "Archives" page, which shows the archived documents only.
        /// It travels with the search (pager, export), set by the action that serves the page.
        /// </summary>
        public bool Archives { get; set; }

        [Display(Name = "Archivé le")]
        [DataType(DataType.Date)]
        public DateTime? DateArchivage { get; set; }

        [Display(Name = "Du")]
        [DataType(DataType.Date)]
        public DateTime? DateDebut { get; set; }

        [Display(Name = "Au")]
        [DataType(DataType.Date)]
        public DateTime? DateFin { get; set; }

        /// <summary>Page of results asked for (1-based); the list shows a page at a time.</summary>
        public int Page { get; set; } = 1;

        // Set by the controller: how many documents match the criteria, and how many pages that makes.
        public int TotalResultats { get; set; }
        public int PageCount { get; set; } = 1;

        public List<DocumentListItemViewModel> Resultats { get; set; } = new();
        public List<Direction> DirectionsDisponibles { get; set; } = new();
        public List<Categorie> CategoriesDisponibles { get; set; } = new();

        // Renseignés par le contrôleur (pas saisis par l'utilisateur).
        public string TitrePage { get; set; } = "Documents";
        public string LibelleBoutonCreation { get; set; } = "+ Nouveau document";
        public string LibelleAucunResultat { get; set; } = "Aucun document ne correspond à ces critères.";
        public string LibelleBoutonImportation { get; set; } = "Importer des documents";
        public bool EspaceSpecialise { get; set; }

        // The dedicated space's type is managed by human resources (read from the database by the controller).
        public bool ManagedByHumanResources { get; set; }

        // The figures above the list and the unread marks of the page (computed by the server, never read from the query).
        [BindNever]
        public DocumentListSummary Summary { get; set; } = DocumentListSummary.Empty;
    }
}

