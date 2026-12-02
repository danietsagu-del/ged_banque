using ged_banque.Models.Enums;

namespace ged_banque.Models
{
    // Notification interne destinée à UN employé précis. C'est ce rattachement à un
    // destinataire unique qui garantit qu'un utilisateur ne peut jamais voir les
    // notifications d'un autre : toutes les lectures filtrent sur DestinataireId.
    public class Notification : BaseEntity
    {
        public Guid DestinataireId { get; set; }
        public Employe Destinataire { get; set; } = null!;

        public TypeNotification Type { get; set; }
        public string Titre { get; set; } = string.Empty;

        // Corps affiché dans l'application. Le même texte sert de base au courriel.
        public string Message { get; set; } = string.Empty;

        // Demande d'accès à l'origine de la notification : le lien est explicite, comme
        // demandé, et permet de retrouver l'une depuis l'autre.
        public Guid? DemandeAccesId { get; set; }
        public DemandeAccesDocument? DemandeAcces { get; set; }

        public Guid? DocumentId { get; set; }
        public Document? Document { get; set; }

        public bool EstLue { get; set; }
        public DateTime? DateLecture { get; set; }

        // --- Suivi de l'envoi du courriel associé ---
        public bool EmailEnvoye { get; set; }
        public DateTime? DateEnvoiEmail { get; set; }

        // Renseignée si l'envoi a échoué : la notification interne reste valable, et
        // l'incident est consultable sans fouiller les journaux.
        public string? ErreurEmail { get; set; }
    }
}
