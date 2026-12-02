using ged_banque.Models;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Security;

/// <summary>
/// The default password of the first user load is the same for everybody and known to many: once a person has chosen their own
/// password, that default can never be chosen again (password change, password link, emergency command).
/// </summary>
public sealed class InitialPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const string ErrorCode = "InitialPasswordReused";

    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        if (string.IsNullOrEmpty(user.InitialPasswordHash) || string.IsNullOrEmpty(password))
            return Task.FromResult(IdentityResult.Success);

        var verdict = manager.PasswordHasher.VerifyHashedPassword(user, user.InitialPasswordHash, password);
        return Task.FromResult(verdict == PasswordVerificationResult.Failed
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError
            {
                Code = ErrorCode,
                Description = "Ce mot de passe est le mot de passe initial : choisissez-en un autre."
            }));
    }
}
