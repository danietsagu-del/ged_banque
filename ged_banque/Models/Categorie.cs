namespace ged_banque.Models
{
   
    // Catégorie thématique de classement 
   
    public class Categorie : BaseEntity
    {
        public string Nom { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public Guid TypeDocumentId { get; set; }
        public TypeDocument TypeDocument { get; set; } = null!;

        public ICollection<Document> Documents { get; set; } = new List<Document>();
    }
}