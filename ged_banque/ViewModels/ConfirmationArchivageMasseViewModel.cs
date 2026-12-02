namespace ged_banque.ViewModels
{
    public class ConfirmationArchivageMasseViewModel
    {
        public List<DocumentArchivableViewModel> DocumentsSelectionnes { get; set; } = new();
        public bool EspaceSpecialise { get; set; }

        /// <summary>The filter that selected the documents: it is carried to the execution, where it names the ZIP.</summary>
        public ArchivageMasseViewModel Filtres { get; set; } = new();
        public string TitrePage { get; set; } = "Confirmer l'archivage";
    }
}
