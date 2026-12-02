using System.ComponentModel.DataAnnotations;

namespace ged_banque.ViewModels;

/// <summary>The password that renews the recovery codes of an account whose second factor is already on.</summary>
public sealed class RenewRecoveryCodesViewModel
{
    [Required(ErrorMessage = "Saisissez votre mot de passe.")]
    [DataType(DataType.Password)]
    [Display(Name = "Mot de passe")]
    public string MotDePasse { get; set; } = string.Empty;
}
