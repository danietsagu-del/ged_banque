namespace ged_banque.Services
{

    public interface IStockageFichiers
    {

        Task<string> EnregistrerAsync(IFormFile fichier, string espace, string? sousDossier = null, CancellationToken ct = default);

        Task<byte[]> LireAsync(string cheminLogique, CancellationToken ct = default);

        bool Existe(string cheminLogique);


        long ObtenirTaille(string cheminLogique);


        // nomFichierCible : permet de renommer le fichier pendant le déplacement (utilisé
        // par l'archivage en masse pour donner au ZIP sa nomenclature définitive une fois
        // le numéro attribué). Null = le nom de fichier actuel est conservé.
        // Lève FileNotFoundException si le fichier source est introuvable : un déplacement
        // qui n'a pas eu lieu ne doit JAMAIS être confondu avec un succès, sinon la base
        // enregistre un chemin qui ne correspond à aucun fichier.
        Task<string> DeplacerAsync(string cheminLogiqueActuel, string nouvelEspace, string? sousDossier = null, CancellationToken ct = default, string? nomFichierCible = null);

        // Ouvre un flux de lecture sans charger le fichier entier en mémoire : indispensable
        // pour alimenter un ZIP contenant potentiellement des dizaines de documents.
        Stream OuvrirLecture(string cheminLogique);

        // Crée un fichier vide dans l'espace temporaire et renvoie le flux d'écriture avec
        // son chemin logique. L'appelant écrit dedans puis, en cas de succès, le déplace
        // vers son espace définitif via DeplacerAsync (sinon SupprimerAsync).
        (Stream Flux, string CheminLogique) CreerFichierTemporaire(string nomFichier, string? sousDossier = null);

        // Supprime un fichier (nettoyage d'un temporaire abandonné). Ne lève pas si absent.
        bool Supprimer(string cheminLogique);

        // Supprime le dossier du chemin logique donné s'il est devenu vide (ex: le dossier
        // Demande_125 après purge de la copie). Ne touche jamais à un dossier non vide.
        bool SupprimerDossierParentSiVide(string cheminLogique);

        // Vrai si le chemin logique désigne bien un fichier de l'espace donné. Utilisé par
        // la purge pour garantir qu'elle ne peut agir que dans l'espace temporaire.
        bool AppartientAEspace(string cheminLogique, string espace);

        // Copie un fichier déjà présent sur le disque (archive historique, serveur de fichiers)
        // vers un espace GED. Le chemin logique renvoyé est celui à stocker en base.
        Task<string> CopierDepuisCheminPhysiqueAsync(string cheminPhysiqueSource, string espace, string? sousDossier = null, CancellationToken ct = default);

        // Inventaire des fichiers d'un espace (tous les espaces si null), sans limite et paresseux : un fichier par
        // élément, avec son chemin logique, sa taille et sa date de dernière écriture (UTC). N'ouvre aucun fichier.
        IEnumerable<StoredFileInfo> ListerFichiers(string? espace = null);

        string CheminRacine { get; }
    }
}

namespace ged_banque.Services
{
    /// <summary>One stored file as seen by the inventory: logical path, size in bytes, last write time (UTC).</summary>
    public sealed record StoredFileInfo(string LogicalPath, long Length, DateTime LastWriteUtc);
}
