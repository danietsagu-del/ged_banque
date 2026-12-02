namespace ged_banque.ViewModels
{
    public class PrevisualisationGuideViewModel
    {
        public Guid GuideId { get; set; }
        public string Titre { get; set; } = string.Empty;
        public bool EstImage { get; set; }
    }
}
