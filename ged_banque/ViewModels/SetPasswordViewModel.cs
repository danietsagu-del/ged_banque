using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class SetPasswordViewModel
    {
        public string UserId { get; set; } = string.Empty;
        public string Token { get; set; } = string.Empty;

        [Required(ErrorMessage = "Saisissez le nouveau mot de passe.")]
        [DataType(DataType.Password)]
        [Display(Name = "Nouveau mot de passe")]
        public string NouveauMotDePasse { get; set; } = string.Empty;

        [Required(ErrorMessage = "Confirmez le nouveau mot de passe.")]
        [DataType(DataType.Password)]
        [Compare(nameof(NouveauMotDePasse), ErrorMessage = "La confirmation ne correspond pas au nouveau mot de passe.")]
        [Display(Name = "Confirmation")]
        public string ConfirmationMotDePasse { get; set; } = string.Empty;
    }
}
