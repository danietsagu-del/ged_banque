using System.ComponentModel.DataAnnotations;
using ged_banque.ViewModels.Validation;

namespace ged_banque.ViewModels
{
    public class EditProfileViewModel
    {
        [Required, Display(Name = "Nom")]
        public string Nom { get; set; } = string.Empty;

        [Required, Display(Name = "Prénom")]
        public string Prenom { get; set; } = string.Empty;

        [Required, EmailAddress, EmailDomaineBancaire, Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;

        [DataType(DataType.Password), Display(Name = "Mot de passe actuel")]
        public string? MotDePasseActuel { get; set; }

        [DataType(DataType.Password), Display(Name = "Nouveau mot de passe")]
        public string? NouveauMotDePasse { get; set; }
    }
}