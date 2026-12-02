using ged_banque.Models;

namespace ged_banque.Services
{
    // Génération et traçabilité des archives ZIP produites par l'archivage en masse.
    public interface IArchiveZipService
    {
        // Construit UNE archive ZIP pour l'opération d'archivage en masse qui vient d'être
        // exécutée, l'enregistre dans l'espace Archives du serveur de fichiers et journalise
        // son contenu en base (une entrée par fichier).
        // Les documents doivent avoir leurs Versions chargées et leurs fichiers déjà déplacés
        // dans l'espace Archives.
        // baseName : nom lisible du ZIP sans extension (le filtre puis la date d'archivage, voir ArchiveNaming). Null = ancienne
        // nomenclature ARCHIVE_{SEGMENT}_{ANNEE}_{NNNN}. Un nom déjà pris reçoit un suffixe « (2) », « (3) »...
        Task<ResultatArchiveZip> CreerPourArchivageMasseAsync(
            IReadOnlyCollection<Document> documents,
            Guid? typeDocumentId,
            Guid? employeId,
            CancellationToken ct = default,
            string? baseName = null);

        // Retrouve, à partir du seul identifiant d'un document, le ou les ZIP qui le
        // contiennent et le nom de ses fichiers à l'intérieur.
        Task<IReadOnlyList<EntreeArchiveZip>> RetrouverEntreesParDocumentAsync(
            Guid documentId, CancellationToken ct = default);
    }

    // Résultat d'une génération d'archive : le ZIP produit, et la liste des versions dont
    // le fichier physique était introuvable (elles ne sont pas dans le ZIP). Cette liste
    // doit remonter à l'utilisateur : elle signale une incohérence entre la base et le
    // serveur de fichiers.
    public record ResultatArchiveZip(ArchiveZip Archive, IReadOnlyList<string> FichiersIntrouvables);
}
