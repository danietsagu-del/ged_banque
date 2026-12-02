using ged_banque.Models.Enums;

namespace ged_banque.Models
{
   
    // Journal des anomalies détectées automatiquement.
    
    public class AnomalieLog : BaseEntity
    {
        public string Description { get; set; } = string.Empty;

        public DateTime DateHeure { get; set; }

        public TypeAnomalie TypeAnomalie { get; set; }

        public bool EstResolue { get; set; } = false;

        // L'Employé qui a déclenché l'anomalie (peut être inconnu -> nullable)
        public Guid? EmployeId { get; set; }
        public Employe? Employe { get; set; }

        // Le document concerné, s'il y en a un (peut être nul, ex: tentative d'accès à une référence inexistante)
        public Guid? DocumentId { get; set; }
        public Document? Document { get; set; }
    }
}
