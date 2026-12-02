using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class ChangePasswordViewModel
    {
        [Required(ErrorMessage = "Saisissez votre mot de passe actuel.")]
        [DataType(DataType.Password)]
        [Display(Name = "Mot de passe actuel")]
        public string MotDePasseActuel { get; set; } = string.Empty;

        [Required(ErrorMessage = "Saisissez le nouveau mot de passe.")]
        [DataType(DataType.Password)]
        [Display(Name = "Nouveau mot de passe")]
        public string NouveauMotDePasse { get; set; } = string.Empty;

        [Required(ErrorMessage = "Confirmez le nouveau mot de passe.")]
        [DataType(DataType.Password)]
        [Compare(nameof(NouveauMotDePasse), ErrorMessage = "La confirmation ne correspond pas au nouveau mot de passe.")]
        [Display(Name = "Confirmation")]
        public string ConfirmationMotDePasse { get; set; } = string.Empty;

        /// <summary>True when the change is imposed (the user cannot go anywhere else).</summary>
        public bool Impose { get; set; }
    }
}
