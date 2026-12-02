using ged_banque.ViewModels;

namespace ged_banque.Services
{
    public interface IImportDocumentsService
    {
        string CheminRacineFichiersHistoriques { get; }

        /// <summary>
        /// Narrows the import root of THIS request to one folder of it (the folder of a space, for human resources): browsing a folder and the
        /// paths named by an uploaded file are then resolved inside that folder only. Null or empty leaves the whole root.
        /// </summary>
        void ConfineTo(string? folderName);

        /// <summary>
        /// The person who imports in THIS request (ImportRules): an archived status needs their right to archive in the direction, and the
        /// author column is applied for an administrator only. Never called: no archived document, no author from the file.
        /// </summary>
        void ActAs(AccessSubject importer);

        Task<string> EnregistrerSourceAsync(IFormFile fichier, CancellationToken ct = default);

        // Identifiant d'import (un Guid) d'un fichier source enregistré, et chemin résolu côté serveur à partir de lui :
        // le navigateur ne renvoie jamais un chemin, seulement l'identifiant. Null si aucun fichier source ne porte cet identifiant.
        Guid? IdentifiantImport(string cheminSourceTemporaire);
        string? ResoudreSource(Guid identifiantImport);

        Task<ResultatAnalyseImportViewModel> AnalyserAsync(string cheminSourceTemporaire, Guid typeDocumentId, CancellationToken ct = default);

        // Parcourt le répertoire du serveur de fichiers (racine configurée dans
        // ImportationHistorique:CheminRacineFichiers), retrouve les anciens fichiers et
        // reconstitue leurs informations : référence historique, nom du document, chemin
        // physique, direction, catégorie, date et statut déduits de l'arborescence.
        // Aucun fichier n'est à désigner un par un.
        Task<ResultatAnalyseImportViewModel> AnalyserDossierAsync(
            string? sousDossier,
            Guid typeDocumentId,
            bool recursif = true,
            string? directionParDefaut = null,
            string? categorieParDefaut = null,
            CancellationToken ct = default);

        // Importe tout ce que le parcours a jugé valide, en conservant les références
        // historiques. Les fichiers déjà présents dans la GED sont ignorés.
        Task<ResultatExecutionImportViewModel> ImporterDossierAsync(
            string? sousDossier,
            Guid typeDocumentId,
            Guid employeImportateurId,
            bool recursif = true,
            string? directionParDefaut = null,
            string? categorieParDefaut = null,
            CancellationToken ct = default);

        Task<ResultatExecutionImportViewModel> ImporterLignesValidesAsync(
            string cheminSourceTemporaire,
            Guid typeDocumentId,
            Guid employeImportateurId,
            CancellationToken ct = default);
    }
}
