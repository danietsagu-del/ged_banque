using Microsoft.AspNetCore.Identity;

namespace ged_banque.Models
{
    
    public class ApplicationUser : IdentityUser
    {
        public bool EstActif { get; set; } = true;

        // Navigation inverse de la relation 1-1
        public Employe? Employe { get; set; }

        /// <summary>True until the user has chosen their own password: every page but the allowed ones is refused.</summary>
        public bool MustChangePassword { get; set; }

        // Password setup link tracking. Issuing a link overwrites all four columns, so the previous link stops
        // working even if its Identity token is still valid. Only the SHA-256 of the token is stored.
        public DateTime? SetupLinkIssuedAt { get; set; }
        public DateTime? SetupLinkExpiresAt { get; set; }
        public DateTime? SetupLinkUsedAt { get; set; }
        public string? SetupLinkTokenHash { get; set; }

        /// <summary>Lockouts since the last successful sign-in: each repeat doubles the next lockout (see LockoutPolicy).</summary>
        public int LockoutCount { get; set; }

        /// <summary>
        /// First user load only: the default password (same for everybody) stops opening the account at this date (local time).
        /// Cleared as soon as the person chooses their own password, or receives a password link.
        /// </summary>
        public DateTime? InitialPasswordExpiresAt { get; set; }

        /// <summary>Hash of the default password the account was loaded with: it can never be chosen again (InitialPasswordValidator).</summary>
        public string? InitialPasswordHash { get; set; }

        /// <summary>Set when the e-mail address changes (used by the account rules and by MFA).</summary>
        public DateTime? EmailChangedAt { get; set; }
    }
}
