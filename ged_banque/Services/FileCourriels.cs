using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;

namespace ged_banque.Services
{
    public class FileCourriels : IFileCourriels
    {
        private readonly ApplicationDbContext _context;

        private readonly TimeProvider _time;

        public FileCourriels(ApplicationDbContext context, TimeProvider time)
        {
            _time = time;
            _context = context;
        }

        public async Task<CourrielSortant> EnfilerAsync(
            string destinataire, string sujet, string corps,
            Guid? notificationId = null, CancellationToken ct = default,
            DateTime? corpsExpireLe = null)
        {
            var courriel = new CourrielSortant
            {
                Destinataire = destinataire,
                Sujet = sujet,
                Corps = corps,
                CorpsExpireLe = corpsExpireLe,
                NotificationId = notificationId,
                Statut = StatutCourriel.EnAttente,
                // Éligible immédiatement : le prochain passage de l'expéditeur le prendra.
                DateProchaineTentative = _time.GetLocalNow().DateTime
            };

            _context.CourrielsSortants.Add(courriel);
            await _context.SaveChangesAsync(ct);

            return courriel;
        }

        public IReadOnlyList<CourrielSortant> Stage(IEnumerable<string> recipients, string subject, string body, Guid? announcementId = null)
        {
            var now = _time.GetLocalNow().DateTime;
            var staged = recipients
                .Select(recipient => new CourrielSortant
                {
                    Destinataire = recipient, Sujet = subject, Corps = body, PublicationAnnouncementId = announcementId,
                    Statut = StatutCourriel.EnAttente, DateProchaineTentative = now
                })
                .ToList();
            _context.CourrielsSortants.AddRange(staged);
            return staged;
        }
    }
}
