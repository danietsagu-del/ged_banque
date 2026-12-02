using ged_banque.Models.Enums;

namespace ged_banque.Models
{
    // Journal d'audit : qui a fait quoi, sur quel élément, quand, avec quel résultat.
    // Distinct d'AnomalieLog (qui ne trace que les incidents/tentatives suspectes) :
    // l'AuditLog trace TOUTES les opérations sensibles, réussies ou non.
    public class AuditLog : BaseEntity
    {
        public DateTime DateHeure { get; set; }

        // Auteur de l'action. Null uniquement pour une tentative de connexion sur un
        // email qui ne correspond à aucun compte (donc à aucun Employe).
        public Guid? EmployeId { get; set; }
        public Employe? Employe { get; set; }

        // Nom affichable de l'auteur, conservé même si EmployeId est null (email
        // saisi lors d'une connexion échouée) ou si l'Employe venait à disparaître.
        public string Acteur { get; set; } = string.Empty;

        public TypeActionAudit TypeAction { get; set; }

        // Document concerné, si l'action en cible un (consultation, téléchargement,
        // publication, archivage, demande d'accès...). Null pour connexion/déconnexion.
        public Guid? DocumentId { get; set; }
        public Document? Document { get; set; }

        // Libellé de la cible pour affichage (référence du document, email tenté, etc.).
        public string Cible { get; set; } = string.Empty;

        public string Details { get; set; } = string.Empty;

        public ResultatAudit Resultat { get; set; } = ResultatAudit.Succes;
    }
}
