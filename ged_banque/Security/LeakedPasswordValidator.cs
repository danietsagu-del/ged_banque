using ged_banque.Models;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Security;

/// <summary>
/// Refuses the leaked password for every account and every path that sets a password (account creation, password
/// link, password change, emergency command).
/// </summary>
public sealed class LeakedPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const string ErrorCode = "LeakedPassword";

    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password) =>
        Task.FromResult(string.Equals(password, LeakedCredentials.AdminPassword, StringComparison.Ordinal)
            ? IdentityResult.Failed(new IdentityError
            {
                Code = ErrorCode,
                Description = "Ce mot de passe a été divulgué et ne peut plus être utilisé. Choisissez-en un autre."
            })
            : IdentityResult.Success);
}
