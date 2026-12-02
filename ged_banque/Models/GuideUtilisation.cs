namespace ged_banque.Models
{
    public class GuideUtilisation : BaseEntity
    {
        public string Titre { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string CheminFichier { get; set; } = string.Empty;

        // Conservé pour proposer un nom de téléchargement propre et connaître le type de fichier.
        public string NomFichierOriginal { get; set; } = string.Empty;

        public Guid PublieParId { get; set; }
        public Employe PubliePar { get; set; } = null!;
    }
}
