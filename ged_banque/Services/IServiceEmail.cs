namespace ged_banque.Services
{
    // Envoi de courriels. Une implémentation unique (SMTP) suffit : tant que la section
    // Email n'est pas configurée, les messages sont journalisés au lieu d'être envoyés,
    // ce qui permet de développer et de recetter sans serveur de messagerie.
    public interface IServiceEmail
    {
        // False quand la section Email est inactive : rien n'est envoyé, et la file ne doit pas marquer
        // les messages comme envoyés.
        bool IsActive { get; }

        // Renvoie null si l'envoi a réussi, sinon le message d'erreur (l'appelant décide
        // quoi en faire : un courriel qui ne part pas ne doit jamais bloquer une opération
        // métier déjà validée).
        Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default);
    }
}
