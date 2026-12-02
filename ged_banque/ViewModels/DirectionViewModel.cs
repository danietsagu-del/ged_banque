using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class DirectionViewModel
    {
        public Guid Id { get; set; }

        [Required, Display(Name = "Nom")]
        public string Nom { get; set; } = string.Empty;

        [Required, Display(Name = "Code")]
        public string Code { get; set; } = string.Empty;
    }
}