namespace ged_banque.Models
{
   
    // Classe de base dont héritent TOUTES les entités du domaine.
    
    public abstract class BaseEntity
    {
       
        public Guid Id { get; set; } = Guid.NewGuid();

        public DateTime DateCreation { get; set; }

        public DateTime? DateDerniereMAJ { get; set; }
    }
}
