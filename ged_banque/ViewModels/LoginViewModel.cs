using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class LoginViewModel
    {
        [Required(ErrorMessage = "L'email est requis.")]
        [EmailAddress]
        [StringLength(254, ErrorMessage = "L'email est trop long.")]
        [Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "Le mot de passe est requis.")]
        [DataType(DataType.Password)]
        [StringLength(256, ErrorMessage = "Le mot de passe est trop long.")]
        [Display(Name = "Mot de passe")]
        public string MotDePasse { get; set; } = string.Empty;

        /// <summary>Where to go after signing in. Only a local address is ever followed.</summary>
        public string? ReturnUrl { get; set; }

    }
}
