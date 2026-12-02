namespace ged_banque.ViewModels
{
    public class EmployeListItemViewModel
    {
        public Guid Id { get; set; }
        public string Matricule { get; set; } = string.Empty;
        public string NomComplet { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Direction { get; set; } = string.Empty;
        public bool EstActif { get; set; }

        /// <summary>A second factor is enrolled for this account.</summary>
        public bool MfaActive { get; set; }

        /// <summary>Still on the default password of the first user load.</summary>
        public bool OnInitialPassword { get; set; }

        /// <summary>The account is locked out right now (too many wrong passwords): the only case where "Déverrouiller" makes sense.</summary>
        public bool LockedOut { get; set; }

        /// <summary>The default password has stopped opening the account: an administrator must send a link.</summary>
        public bool InitialPasswordExpired { get; set; }
    }
}
