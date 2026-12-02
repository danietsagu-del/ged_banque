namespace ged_banque.ViewModels
{
    public class PrevisualisationViewModel
    {
        public Guid DocumentId { get; set; }
        public Guid VersionId { get; set; }
        public string Reference { get; set; } = string.Empty;
        public string Titre { get; set; } = string.Empty;
        public int NumeroVersion { get; set; }
        public bool EstImage { get; set; }

        // true si l'on prévisualise une version archivée (obsolète) -> avertissement affiché.
        public bool EstArchivee { get; set; }
    }
}