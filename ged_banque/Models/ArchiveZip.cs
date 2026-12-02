namespace ged_banque.Models
{
    // Une archive ZIP correspond à UNE opération d'archivage en masse, jamais à un seul
    // document : elle regroupe les fichiers physiques de tous les documents traités par
    // l'opération. Le détail du contenu (quel document, sous quel nom de fichier) est
    // porté par EntreeArchiveZip.
    public class ArchiveZip : BaseEntity
    {
        // Nomenclature : ARCHIVE_{SEGMENT}_{ANNEE}_{NNNN}.zip
        // ex. ARCHIVE_PROCEDURES_2026_0001.zip — unique en base.
        public string NomFichier { get; set; } = string.Empty;

        // Chemin LOGIQUE dans le service de stockage (ex: "archive/ARCHIVE_..._0001.zip").
        // Jamais un chemin physique en dur : la racine reste configurable.
        public string CheminFichier { get; set; } = string.Empty;

        // Année et numéro séquentiel de l'archive. Le couple (Annee, Numero) est unique :
        // c'est la garantie technique qu'aucun doublon de nomenclature ne peut exister.
        public int Annee { get; set; }
        public int Numero { get; set; }

        // Segment de la nomenclature dérivé du type de document (PROCEDURES, NOTES_SERVICE...).
        public string SegmentType { get; set; } = string.Empty;

        // Type de document concerné par l'opération d'archivage en masse.
        public Guid? TypeDocumentId { get; set; }
        public TypeDocument? TypeDocument { get; set; }

        // Date de création de l'archive (distincte de DateCreation, conservée explicitement
        // car c'est une donnée métier exploitée dans les recherches d'archives).
        public DateTime DateArchivage { get; set; }

        public int NombreDocuments { get; set; }
        public int NombreFichiers { get; set; }
        public long TailleOctets { get; set; }

        /// <summary>SHA-256 of the ZIP file (lowercase hexadecimal).</summary>
        public string? Sha256 { get; set; }

        // Auteur de l'opération d'archivage en masse.
        public Guid? CreeParId { get; set; }
        public Employe? CreePar { get; set; }

        public ICollection<EntreeArchiveZip> Entrees { get; set; } = new List<EntreeArchiveZip>();
    }
}
