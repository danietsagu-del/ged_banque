using ged_banque.Models;

namespace ged_banque.Services
{
    // Notifications internes + courriels associés, toujours rattachés à la demande d'accès
    // concernée. Toutes les lectures exigent l'identifiant du destinataire : il est donc
    // impossible de consulter les notifications d'un autre utilisateur.
    public sealed record NotificationsPage(IReadOnlyList<Notification> Items, int Page, int PageCount, int Total, int Unread);

    /// <summary>
    /// What a person has not read yet: the total shown on the bell, and, for the publications, how many documents per document type
    /// (the badge of each space in the sidebar). A publication whose document the person may no longer see is counted nowhere.
    /// </summary>
    public sealed record UnreadNotifications(int Total, IReadOnlyDictionary<Guid, int> NewDocumentsByType)
    {
        public static readonly UnreadNotifications None = new(0, new Dictionary<Guid, int>());
    }

    public interface INotificationService
    {
        // Vers tous les administrateurs : un agent vient de soumettre une demande d'accès.
        Task NotifierNouvelleDemandeAsync(Guid demandeId, CancellationToken ct = default);

        // Vers le demandeur : décision de l'administrateur (acceptée, refusée, révoquée).
        // Pour une acceptation, l'échéance de mise à disposition est reprise dans le message.
        Task NotifierDecisionAsync(Guid demandeId, CancellationToken ct = default);

        /// <summary>
        /// A document or a new version has just been published: one unread notification for every person who may see it, except
        /// the publisher. A person who has not opened the document since the previous publication keeps ONE notification, brought
        /// up to date. Never throws (a publication already saved must not fail because of its notifications); returns how many
        /// people were told.
        /// </summary>
        Task<int> NotifyPublicationAsync(Guid documentId, Guid? publisherEmployeId, int? newVersionNumber = null, CancellationToken ct = default);

        // The access period of an accepted request is over (automatic revocation): the requester is told IN THE APPLICATION ONLY,
        // never by e-mail. A disabled account is told nothing. Never throws on a missing request.
        Task NotifierExpirationAsync(Guid demandeId, CancellationToken ct = default);

        // One page of the recipient's notifications, newest first. The page number is clamped to the existing pages.
        // The subject is the recipient: publications of documents they may no longer see are left out.
        Task<NotificationsPage> ListerPagineAsync(AccessSubject subject, int page, int taillePage, CancellationToken ct = default);

        /// <summary>The counters of the bell and of the sidebar, in one query.</summary>
        Task<UnreadNotifications> CountUnreadAsync(AccessSubject subject, CancellationToken ct = default);

        /// <summary>The person has opened the document: its publication notifications are read.</summary>
        Task MarkDocumentReadAsync(Guid destinataireId, Guid documentId, CancellationToken ct = default);

        /// <summary>The request has been decided or closed: the "new request" notifications of the administrators have nothing left to say.</summary>
        Task MarkRequestHandledAsync(Guid demandeId, CancellationToken ct = default);

        /// <summary>The person has read the decisions on their requests ("Mes demandes d'accès"): the matching notifications are read too.</summary>
        Task MarkDecisionsReadAsync(Guid destinataireId, CancellationToken ct = default);

        // Le destinataire est exigé en plus de l'identifiant : marquer lue la notification
        // de quelqu'un d'autre est impossible.
        Task MarquerLueAsync(Guid notificationId, Guid destinataireId, CancellationToken ct = default);

        Task MarquerToutesLuesAsync(Guid destinataireId, CancellationToken ct = default);
    }
}
