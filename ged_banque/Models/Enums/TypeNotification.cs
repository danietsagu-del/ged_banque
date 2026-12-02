namespace ged_banque.Models.Enums
{
    // Nature d'une notification interne.
    public enum TypeNotification
    {
        // Vers l'administrateur : un agent vient de demander l'accès à un document archivé.
        NouvelleDemandeAcces = 0,

        // Vers le demandeur : décision de l'administrateur.
        DemandeAccesAcceptee = 1,
        DemandeAccesRefusee = 2,

        // Vers le demandeur : l'accès accordé lui a été retiré avant son expiration.
        DemandeAccesRevoquee = 3,

        // To every person who may see it: a document (or a new version of it) has just been published. No e-mail goes with it
        // (the publisher sends one from the "Notifier par mail" page when they want to).
        DocumentPublished = 4,

        // To the requester: the access period of an accepted request is over and the request was revoked by itself.
        // In-app only, no e-mail (an expiry is expected, not news).
        AccessExpired = 5
    }
}
