using ged_banque.Models;

namespace ged_banque.Services
{
    // Récupération temporaire d'un document archivé, après acceptation d'une demande d'accès.
    // L'application retrouve seule le ZIP puis le fichier concerné : l'administrateur ne
    // cherche rien manuellement sur le serveur de fichiers, et l'utilisateur n'y accède
    // jamais directement — il ne voit que le flux renvoyé par l'application.
    public interface IRecuperationArchiveService
    {
        // Enregistre une nouvelle demande en lui attribuant son numéro lisible (Demande_125), après avoir vérifié
        // les règles : une seule demande en attente par document et par utilisateur, délai après un refus,
        // plafonds de demandes en attente et par jour. Numérotation, contrôles et insertion sont faits dans la même
        // transaction : deux demandes simultanées ne peuvent pas obtenir le même numéro.
        Task<CreationDemandeResultat> CreerDemandeAsync(
            Guid documentId, Guid demandeurId, string motif, CancellationToken ct = default);

        // Extrait le document de la demande dans Temporaire/Demande_{Numero}/ et enregistre
        // sur la demande le ZIP d'origine, le nom du fichier dans le ZIP et le chemin de la
        // copie. Renvoie le chemin LOGIQUE de la copie extraite.
        Task<string> ExtrairePourDemandeAsync(DemandeAccesDocument demande, CancellationToken ct = default);

        // Chemin logique de la copie temporaire, ré-extraite automatiquement si le fichier a
        // disparu (purge du dossier temporaire, redémarrage sur un autre serveur...).
        Task<string> ObtenirCopieTemporaireAsync(DemandeAccesDocument demande, CancellationToken ct = default);

        // Supprime la copie temporaire (accès révoqué ou expiré) et efface sa trace sur la
        // demande. La demande elle-même est conservée, et le ZIP d'origine n'est pas touché.
        Task SupprimerCopieTemporaireAsync(DemandeAccesDocument demande, CancellationToken ct = default);

        // Recherche les copies temporaires expirées et les supprime. Renvoie le nombre de
        // copies purgées. Appelée périodiquement par le service de fond.
        Task<int> PurgerCopiesExpireesAsync(CancellationToken ct = default);

        // Durée de mise à disposition configurée (RecuperationArchive:DureeAccesHeures).
        TimeSpan DureeAcces { get; }
    }
}

namespace ged_banque.Services
{
    public enum ResultatCreationDemande
    {
        Creee,
        DejaEnAttente,
        DelaiApresRefus,
        TropDeDemandesEnAttente,
        LimiteJournaliereAtteinte
    }

    /// <summary>Outcome of an access request creation. <see cref="Demande"/> is the new request, or the pending one.</summary>
    public sealed record CreationDemandeResultat(
        ResultatCreationDemande Resultat, DemandeAccesDocument? Demande = null, DateTime? PossibleApres = null);
}
