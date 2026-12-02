using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ged_banque.Controllers;

/// <summary>
/// The second factor once it is on. Renewing the recovery codes asks for the password: a stolen session alone must never
/// produce a working second factor. (Enrolment itself stays in AccountController.EnrollMfa, which no longer shows the key
/// nor enrols again once the second factor is on.)
/// </summary>
[Authorize(Roles = RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
public sealed class MfaController(
    SignInManager<ApplicationUser> signInManager,
    UserManager<ApplicationUser> userManager,
    IAdminLoginLimiter adminLimiter,
    IAdminAlarm adminAlarm,
    IAuditService audit,
    TimeProvider time,
    ILogger<MfaController> logger) : Controller
{
    public const string WrongPassword = "Mot de passe incorrect : les codes de récupération n'ont pas été renouvelés.";

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> RenewRecoveryCodes(RenewRecoveryCodesViewModel vm)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null) return Challenge();
        if (!await userManager.GetTwoFactorEnabledAsync(user)) return RedirectToAction("EnrollMfa", "Account");

        var page = new EnrollMfaViewModel { AlreadyEnabled = true };
        if (!ModelState.IsValid) return View("~/Views/Account/EnrollMfa.cshtml", page);

        bool administrator = await userManager.IsInRoleAsync(user, RoleNames.AdministrateurIT);
        var limitKey = ClientAddress.RateLimitKey(HttpContext.Connection.RemoteIpAddress);
        if ((administrator && adminLimiter.IsBlocked(user.Id, limitKey)) || await userManager.IsLockedOutAsync(user))
        {
            ModelState.AddModelError(string.Empty, "Trop d'échecs : réessayez plus tard.");
            return View("~/Views/Account/EnrollMfa.cshtml", page);
        }

        // Counted like a wrong current password at ChangePassword: administrators per account and address, others by Identity's lockout.
        var check = await signInManager.CheckPasswordSignInAsync(user, vm.MotDePasse, lockoutOnFailure: !administrator);
        if (!check.Succeeded)
        {
            if (administrator && adminLimiter.RecordFailure(user.Id, limitKey))
                await adminAlarm.RaiseAsync(user, ClientAddress.Normalize(HttpContext.Connection.RemoteIpAddress), "renouvellement des codes de récupération");
            await SafeAudit.RunAsync(logger, () => audit.JournaliserAsync(user, TypeActionAudit.ConnexionEchouee,
                user.Email ?? string.Empty, "Mot de passe incorrect (renouvellement des codes de récupération).", ResultatAudit.Echec));

            if (check.IsLockedOut)
            {
                // Same series as a sign-in lockout (AccountController.ApplyRepeatedLockoutAsync): each repeat lasts longer.
                await userManager.SetLockoutEndDateAsync(user, time.GetUtcNow() + LockoutPolicy.Duration(user.LockoutCount));
                user.LockoutCount++;
                await userManager.UpdateAsync(user);
                await userManager.UpdateSecurityStampAsync(user); // every session of the account falls
                await signInManager.SignOutAsync();
                return RedirectToAction("Login", "Account");
            }

            ModelState.AddModelError(nameof(vm.MotDePasse), WrongPassword);
            return View("~/Views/Account/EnrollMfa.cshtml", page);
        }

        var codes = await userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10); // the previous codes stop working
        await SafeAudit.RunAsync(logger, () => audit.JournaliserAsync(user, TypeActionAudit.MfaEnrolled,
            user.Email ?? string.Empty, "Codes de récupération renouvelés (mot de passe vérifié)."));

        return View("~/Views/Account/EnrollMfa.cshtml", new EnrollMfaViewModel { AlreadyEnabled = true, RecoveryCodes = codes?.ToList() });
    }
}
