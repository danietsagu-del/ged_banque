namespace ged_banque.Models
{

    // Représente la personne physique (matricule, nom, direction...).
    // Relié à un compte Utilisateur via une relation 1-1 : c'est ce lien
   
    public class Employe : BaseEntity
    {
        public string Matricule { get; set; } = string.Empty;

        public string Nom { get; set; } = string.Empty;

        public string Prenom { get; set; } = string.Empty;

        // Relation 1-1 avec ApplicationUser (Identity) 
    
        public string UtilisateurId { get; set; } = string.Empty;
        public ApplicationUser Utilisateur { get; set; } = null!;

        // Direction de rattachement 
        public Guid DirectionId { get; set; }
        public Direction Direction { get; set; } = null!;

        // Hiérarchie : un Éditeur voit/gère les Agents qu'il a créés
        public Guid? CreeParEmployeId { get; set; }
        public Employe? CreePar { get; set; }

       
        public ICollection<Document> DocumentsPublies { get; set; } = new List<Document>();
        public ICollection<AnomalieLog> AnomaliesDeclenchees { get; set; } = new List<AnomalieLog>();
    }
}