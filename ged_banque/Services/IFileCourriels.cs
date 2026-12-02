using ged_banque.Models;

namespace ged_banque.Services
{
    // File d'attente des courriels. Les opérations métier n'envoient jamais un message
    // directement : elles le déposent ici (écriture en base, instantanée), et un service de
    // fond s'occupe de l'expédition et des réessais.
    public interface IFileCourriels
    {
        Task<CourrielSortant> EnfilerAsync(
            string destinataire, string sujet, string corps,
            Guid? notificationId = null, CancellationToken ct = default,
            DateTime? corpsExpireLe = null);

        // Adds one message per recipient to the queue WITHOUT saving: the caller saves them in its own unit of work, so
        // that the messages and the operation that produced them are written together or not at all.
        // <paramref name="announcementId"/> ties the messages to the announcement of a publication (history, cancellation).
        IReadOnlyList<CourrielSortant> Stage(IEnumerable<string> recipients, string subject, string body, Guid? announcementId = null);
    }
}
