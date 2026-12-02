using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels
{
    public class LoginMfaViewModel
    {
        [Required(ErrorMessage = "Saisissez le code à 6 chiffres."), StringLength(16)]
        [Display(Name = "Code de l'application d'authentification")]
        public string Code { get; set; } = string.Empty;

        public string? ReturnUrl { get; set; }
    }

    public class LoginRecoveryCodeViewModel
    {
        [Required(ErrorMessage = "Saisissez un code de récupération."), StringLength(32)]
        [Display(Name = "Code de récupération")]
        public string Code { get; set; } = string.Empty;

        public string? ReturnUrl { get; set; }
    }

    public class EnrollMfaViewModel
    {
        public string SharedKey { get; set; } = string.Empty;
        public string QrCodeDataUri { get; set; } = string.Empty;

        [Required(ErrorMessage = "Saisissez le code affiché par l'application."), StringLength(16)]
        [Display(Name = "Code de vérification")]
        public string Code { get; set; } = string.Empty;

        /// <summary>Shown ONCE, right after a successful enrolment.</summary>
        public IReadOnlyList<string>? RecoveryCodes { get; set; }

        /// <summary>The second factor is already on: the page shows no key, only the renewal of the recovery codes (password required).</summary>
        public bool AlreadyEnabled { get; set; }
    }
}
