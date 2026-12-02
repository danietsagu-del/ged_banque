using ged_banque.Models.Enums;

namespace ged_banque.Models
{
    // Un courriel en attente d'expédition. La file est persistée en base (et non gardée en
    // mémoire) pour qu'un redémarrage de l'application ne perde aucun message : au
    // démarrage, tout ce qui n'est pas encore parti est simplement repris.
    public class CourrielSortant : BaseEntity
    {
        public string Destinataire { get; set; } = string.Empty;
        public string Sujet { get; set; } = string.Empty;
        public string Corps { get; set; } = string.Empty;

        // A message carrying a secret (a password link) is useless, and a liability, once the link has expired:
        // from this date the body is emptied and an unsent message is abandoned (see ExpeditionCourrielsService).
        public DateTime? CorpsExpireLe { get; set; }

        // Lease of the dispatcher that took the message (renewed before each send). An "EnCours" message whose lease has
        // expired is taken back by the next pass: a crashed instance never blocks a message for ever.
        public DateTime? ReservedAt { get; set; }

        public StatutCourriel Statut { get; set; } = StatutCourriel.EnAttente;

        // Notification interne à l'origine du courriel : elle est mise à jour à l'issue de
        // l'envoi (réussi ou définitivement échoué).
        public Guid? NotificationId { get; set; }
        public Notification? Notification { get; set; }

        // The announcement of a publication this e-mail belongs to (null for every other e-mail): lets the history show how far the
        // delivery went, and lets the sender drop the message if the document was blocked or archived meanwhile.
        public Guid? PublicationAnnouncementId { get; set; }
        public PublicationAnnouncement? PublicationAnnouncement { get; set; }

        public int NombreTentatives { get; set; }

        // Date à partir de laquelle une (nouvelle) tentative est permise. Elle recule à
        // chaque échec, selon un délai qui double : 1, 2, 4, 8... minutes.
        public DateTime DateProchaineTentative { get; set; }

        public DateTime? DateEnvoi { get; set; }
        public string? DerniereErreur { get; set; }
    }
}
