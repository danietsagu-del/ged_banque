using System.ComponentModel.DataAnnotations;
using ged_banque.Models;
using ged_banque.ViewModels.Validation;

namespace ged_banque.ViewModels
{
    public class EditAccountViewModel
    {
        public Guid EmployeId { get; set; }

        [Required, Display(Name = "Nom")]
        public string Nom { get; set; } = string.Empty;

        [Required, Display(Name = "Prénom")]
        public string Prenom { get; set; } = string.Empty;

        [Required, EmailAddress, EmailDomaineBancaire, Display(Name = "Email")]
        public string Email { get; set; } = string.Empty;

        [Required, Display(Name = "Direction")]
        public Guid DirectionId { get; set; }

        [Required, Display(Name = "Rôle")]
        public string Role { get; set; } = string.Empty;

        public List<Direction> DirectionsDisponibles { get; set; } = new();
        public List<string> RolesDisponibles { get; set; } = new();
    }
}
