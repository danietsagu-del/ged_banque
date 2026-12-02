using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class AuditService : IAuditService
    {
        private readonly ApplicationDbContext _context;
        private readonly TimeProvider _time;
        private readonly IAuditMirror _mirror;

        public AuditService(ApplicationDbContext context, TimeProvider time, IAuditMirror mirror)
        {
            _time = time;
            _mirror = mirror;
            _context = context;
        }

        public Task JournaliserAsync(Employe? employe, TypeActionAudit type, string cible,
            string details = "", ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null)
        {
            return SaveAsync(new AuditLog
            {
                DateHeure = _time.GetLocalNow().DateTime,
                EmployeId = employe?.Id,
                Acteur = employe != null ? $"{employe.Prenom} {employe.Nom}" : "Inconnu",
                TypeAction = type,
                DocumentId = documentId,
                Cible = cible,
                Details = details,
                Resultat = resultat
            });
        }

        public async Task JournaliserAsync(ApplicationUser? utilisateur, TypeActionAudit type, string cible,
            string details = "", ResultatAudit resultat = ResultatAudit.Succes, Guid? documentId = null)
        {
            Employe? employe = utilisateur == null ? null : await _context.Employes
                .FirstOrDefaultAsync(e => e.UtilisateurId == utilisateur.Id);

            await SaveAsync(new AuditLog
            {
                DateHeure = _time.GetLocalNow().DateTime,
                EmployeId = employe?.Id,
                Acteur = employe != null ? $"{employe.Prenom} {employe.Nom}" : (utilisateur?.Email ?? "Inconnu"),
                TypeAction = type,
                DocumentId = documentId,
                Cible = cible,
                Details = details,
                Resultat = resultat
            });
        }

        public Task JournaliserTentativeAsync(string acteurLibre, TypeActionAudit type, string details,
            ResultatAudit resultat = ResultatAudit.Echec)
        {
            return SaveAsync(new AuditLog
            {
                DateHeure = _time.GetLocalNow().DateTime,
                EmployeId = null,
                Acteur = acteurLibre,
                TypeAction = type,
                Cible = acteurLibre,
                Details = details,
                Resultat = resultat
            });
        }

        // Every audit row goes through here: bounded text, one INSERT (never an UPDATE), and a copy of the
        // important events outside the database whether or not the database write succeeded.
        private async Task SaveAsync(AuditLog entry)
        {
            entry.Acteur = AuditText.Truncate(entry.Acteur, AuditText.ActorMaxLength);
            entry.Cible = AuditText.Truncate(entry.Cible, AuditText.TargetMaxLength);
            entry.Details = AuditText.Truncate(entry.Details, AuditText.DetailsMaxLength);

            _context.AuditLogs.Add(entry);

            var persisted = false;
            try
            {
                await _context.SaveChangesAsync();
                persisted = true;
            }
            catch
            {
                // A row that failed to save must not stay tracked and make every later save fail.
                _context.Entry(entry).State = EntityState.Detached;
                throw;
            }
            finally
            {
                _mirror.Write(entry, persisted);
            }
        }
    }
}
