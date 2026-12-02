namespace ged_banque.Models
{
    // Contenu d'une archive ZIP : une ligne par fichier réellement placé dans le ZIP.
    // Un document ayant plusieurs versions produit plusieurs entrées — l'historique des
    // versions est donc intégralement conservé dans l'archive comme en base.
    // C'est cette table qui permet de répondre à « dans quel ZIP se trouve PRO-0003 ? »
    // à partir du seul identifiant du document.
    public class EntreeArchiveZip : BaseEntity
    {
        public Guid ArchiveZipId { get; set; }
        public ArchiveZip ArchiveZip { get; set; } = null!;

        public Guid DocumentId { get; set; }
        public Document Document { get; set; } = null!;

        // Version physique archivée. Nullable pour ne jamais bloquer la traçabilité si la
        // version venait à être purgée : le nom du fichier dans le ZIP reste, lui, connu.
        public Guid? VersionDocumentId { get; set; }
        public VersionDocument? Version { get; set; }

        // Nom exact du fichier À L'INTÉRIEUR du ZIP (ex: "PRO-0003.pdf").
        public string NomFichierDansZip { get; set; } = string.Empty;

        // Référence du document recopiée telle quelle au moment de l'archivage : elle sert
        // de repère lisible et n'est JAMAIS régénérée par le générateur de références.
        public string ReferenceDocument { get; set; } = string.Empty;

        public int NumeroVersion { get; set; }
        public long TailleOctets { get; set; }
    }
}
