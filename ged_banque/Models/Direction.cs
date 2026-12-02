namespace ged_banque.Models
{
    
    public class Direction : BaseEntity
    {
        public string Nom { get; set; } = string.Empty;

        public string Code { get; set; } = string.Empty;

        public ICollection<Employe> Employes { get; set; } = new List<Employe>();
        public ICollection<Document> Documents { get; set; } = new List<Document>();
        // Navigation inverse "Document.DirectionsAutorisees"
        public ICollection<Document> DocumentsAutorises { get; set; } = new List<Document>();
    }
}

