using ged_banque.Models.Enums;

namespace ged_banque.ViewModels
{
    public class DocumentListItemViewModel
    {
        public Guid Id { get; set; }
        public string Reference { get; set; } = string.Empty;
        public string Titre { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public string Categorie { get; set; } = string.Empty;
        public string TypeDocument { get; set; } = string.Empty;
        public DateTime DatePublication { get; set; }
        public string Auteur { get; set; } = string.Empty;
        public bool VisibleParTous { get; set; }
        public bool EstBloque { get; set; }
      
        // Statut du DOCUMENT (En cours / Archivé) - distinct du statut de ses versions.
        public StatutDocument Statut { get; set; }
        public DateTime? DateArchivage { get; set; }
    }
}