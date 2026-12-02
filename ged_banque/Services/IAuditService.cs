using ged_banque.Models;
using ged_banque.Models.Enums;

namespace ged_banque.Services
{
    public interface IAuditService
    {
        
        Task JournaliserAsync(Employe? employe, TypeActionAudit type, string cible,
            string details = "", ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null);

 
        Task JournaliserAsync(ApplicationUser? utilisateur, TypeActionAudit type, string cible,
            string details = "", ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null);

        Task JournaliserTentativeAsync(string acteurLibre, TypeActionAudit type, string details,
            ResultatAudit resultat = ResultatAudit.Echec);
    }
}
