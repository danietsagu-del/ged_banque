using System.ComponentModel.DataAnnotations;
using ged_banque.Models;
using ged_banque.ViewModels.Validation;

namespace ged_banque.ViewModels
{
    public class CreateEmployeViewModel
    {

        public string Matricule { get; set; } = string.Empty;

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

        // Listes de choix pour les <select>, remplies par le contrôleur avant l'affichage
        public List<Direction> DirectionsDisponibles { get; set; } = new();
        public List<string> RolesDisponibles { get; set; } = new();
    }
}