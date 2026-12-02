using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.Extensions.Options;
using ged_banque.Security;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
    [Authorize]
    public class AccountController : Controller
    {
        private readonly SignInManager<ApplicationUser> _signInManager;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IAuditService _audit;
        private readonly ILoginFailureAggregator _loginFailures;
        private readonly ILogger<AccountController> _logger;
        private readonly ApplicationDbContext _context;
        private readonly ICurrentUser _currentUser;
        private readonly IAdminNetworkPolicy _adminNetworks;
        private readonly IAdminLoginLimiter _adminLimiter;
        private readonly IFileCourriels _mailQueue;
        private readonly SecurityOptions _security;
        private readonly TimeProvider _time;

        public AccountController(SignInManager<ApplicationUser> signInManager, UserManager<ApplicationUser> userManager,
            IAuditService audit, ILoginFailureAggregator loginFailures, ILogger<AccountController> logger,
            ApplicationDbContext context, ICurrentUser currentUser,
            IAdminNetworkPolicy adminNetworks, IAdminLoginLimiter adminLimiter, IFileCourriels mailQueue,
            IOptions<SecurityOptions> security, TimeProvider time)
        {
            _adminNetworks = adminNetworks;
            _adminLimiter = adminLimiter;
            _mailQueue = mailQueue;
            _security = security.Value;
            _time = time;
            _currentUser = currentUser;
            _context = context;
            _signInManager = signInManager;
            _userManager = userManager;
            _audit = audit;
            _loginFailures = loginFailures;
            _logger = logger;
        }

        [HttpGet]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        public async Task<IActionResult> Login(string? returnUrl = null)
        {
            if (User.Identity?.IsAuthenticated == true)
            {
                var utilisateurConnecte = await _userManager.GetUserAsync(User);
                if (utilisateurConnecte != null)
                    return await RedirectionSelonRole(utilisateurConnecte, returnUrl);
            }

            return View(new LoginViewModel { ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null });
        }

        private const string LoginRefused =
            "Identifiants invalides, compte désactivé ou temporairement bloqué. Vérifiez votre saisie ou réessayez plus tard.";

        // One verification of a real-looking hash, whatever the account: the response time must not tell whether an
        // address exists, is disabled, is locked, is an administrator or comes from the wrong network.
        private static readonly ApplicationUser DummyUser = new() { UserName = "dummy" };
        private static string? _dummyHash;

        private void SpendTheSameTime(string password)
        {
            _dummyHash ??= _userManager.PasswordHasher.HashPassword(DummyUser, "Dummy#Password-0");
            _userManager.PasswordHasher.VerifyHashedPassword(DummyUser, _dummyHash, password);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> Login(LoginViewModel vm, [FromServices] IInitialPasswordSignIn initialPassword)
        {
            if (!ModelState.IsValid)
                return View(vm);

            var address = HttpContext.Connection.RemoteIpAddress;
            var client = ClientAddress.Normalize(address);
            var limitKey = ClientAddress.RateLimitKey(address); // counts an IPv6 client by its /64 network

            ActionResult Refuse()
            {
                ModelState.AddModelError(string.Empty, LoginRefused);
                vm.MotDePasse = string.Empty;
                return View(vm);
            }

            var utilisateur = await _userManager.FindByEmailAsync(vm.Email);
            if (utilisateur == null)
            {
                SpendTheSameTime(vm.MotDePasse);
                // Unknown address: counted per client address (one aggregated audit row per window), so that an
                // anonymous caller cannot fill the audit table.
                _loginFailures.Record(limitKey);
                return Refuse();
            }

            if (!utilisateur.EstActif)
            {
                SpendTheSameTime(vm.MotDePasse);
                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur,
                    TypeActionAudit.ConnexionEchouee, utilisateur.Email ?? string.Empty, "Compte désactivé.", ResultatAudit.Echec));
                return Refuse();
            }

            // The default password of the first user load is valid for a limited time: past it the account is refused like any wrong
            // password (one message) until an administrator sends a link; the audit row says why.
            if (utilisateur.InitialPasswordExpiresAt is { } initialExpiry && initialExpiry <= _time.GetLocalNow().DateTime)
            {
                SpendTheSameTime(vm.MotDePasse);
                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.ConnexionEchouee,
                    utilisateur.Email ?? string.Empty, "Mot de passe initial expiré : un lien de réinitialisation est nécessaire.", ResultatAudit.Echec));
                return Refuse();
            }

            bool administrateur = await _userManager.IsInRoleAsync(utilisateur, RoleNames.AdministrateurIT);

            // Q11: an administrator outside the allowed networks is refused without counting a failure.
            if (administrateur && !_adminNetworks.IsAllowed(address))
            {
                SpendTheSameTime(vm.MotDePasse);
                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.ConnexionEchouee,
                    utilisateur.Email ?? vm.Email, "Connexion administrateur refusée : réseau non autorisé.", ResultatAudit.Echec));
                return Refuse();
            }

            if (administrateur && _adminLimiter.IsBlocked(utilisateur.Id, limitKey))
            {
                SpendTheSameTime(vm.MotDePasse);
                return Refuse();
            }

            if (await _userManager.IsLockedOutAsync(utilisateur))
            {
                SpendTheSameTime(vm.MotDePasse);
                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.ConnexionEchouee,
                    utilisateur.Email ?? vm.Email, "Compte verrouillé après plusieurs échecs.", ResultatAudit.Echec));
                return Refuse();
            }

            if (string.IsNullOrEmpty(utilisateur.PasswordHash))
                SpendTheSameTime(vm.MotDePasse); // a password-less account fails fast otherwise

            // Administrators: no global lockout (limited per account and address instead). Others: Identity lockout.
            // Never a persistent cookie (Q3).
            var resultat = await _signInManager.PasswordSignInAsync(
                utilisateur, vm.MotDePasse, isPersistent: false, lockoutOnFailure: !administrateur);

            if (resultat.RequiresTwoFactor)
                return RedirectToAction(nameof(LoginMfa), new { returnUrl = vm.ReturnUrl });

            if (!resultat.Succeeded)
            {
                if (administrateur && _adminLimiter.RecordFailure(utilisateur.Id, limitKey))
                    await RaiseAdminAlarmAsync(utilisateur, client);

                // Identity applied its fixed 15 minutes: a repeat of the lockout of the same account lasts twice as long.
                if (resultat.IsLockedOut && !administrateur)
                    await ApplyRepeatedLockoutAsync(utilisateur);

                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.ConnexionEchouee,
                    utilisateur.Email ?? vm.Email,
                    resultat.IsLockedOut ? "Compte verrouillé après plusieurs échecs." : "Mot de passe incorrect.", ResultatAudit.Echec));
                return Refuse();
            }

            if (administrateur) _adminLimiter.Reset(utilisateur.Id, limitKey);

            // The shared default password of the first load opens no session: the account's own mailbox receives the link.
            InitialPasswordDivert? divert;
            try { divert = await initialPassword.DivertToEmailedLinkAsync(utilisateur); }
            catch { await _signInManager.SignOutAsync(); throw; } // an unexpected failure never leaves the default password's session open
            if (divert is not null)
            {
                await _signInManager.SignOutAsync();
                TempData[divert.LinkSent ? "Message" : "Erreur"] = divert.Message;
                return RedirectToAction(nameof(Login));
            }
            if (utilisateur.LockoutCount != 0)
            {
                utilisateur.LockoutCount = 0; // a successful sign-in ends the series of lockouts
                await _userManager.UpdateAsync(utilisateur);
            }

            await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.Connexion,
                utilisateur.Email ?? vm.Email, "Connexion réussie."));

            return await RedirectionSelonRole(utilisateur, vm.ReturnUrl);
        }

        // Identity locked the account for its fixed 15 minutes: the lockout lasts as long as the series requires (15 min, 30 min, 1 h...).
        private async Task ApplyRepeatedLockoutAsync(ApplicationUser user)
        {
            await _userManager.SetLockoutEndDateAsync(user, _time.GetUtcNow() + LockoutPolicy.Duration(user.LockoutCount));
            user.LockoutCount++;
            await _userManager.UpdateAsync(user);
        }

        // Repeated failures on an administrator account from one address: an anomaly and a mail to the security mailbox.
        private async Task RaiseAdminAlarmAsync(ApplicationUser administrateur, string client, string what = "mots de passe")
        {
            await SafeAudit.RunAsync(_logger, async () =>
            {
                _context.AnomaliesLog.Add(new AnomalieLog
                {
                    TypeAnomalie = TypeAnomalie.AccesNonAutorise,
                    Description = $"Échecs répétés ({what}) sur le compte administrateur « {administrateur.Email} » depuis l'adresse {client} : cette adresse est bloquée 15 minutes pour ce compte, ou le compte lui-même une heure.",
                    DateHeure = _time.GetLocalNow().DateTime,
                    EstResolue = false
                });
                await _context.SaveChangesAsync();

                if (!string.IsNullOrWhiteSpace(_security.AlertEmail))
                    await _mailQueue.EnfilerAsync(_security.AlertEmail, "[GED] ALERTE : échecs répétés sur un compte administrateur",
                        $"Plusieurs échecs de connexion ont visé le compte administrateur « {administrateur.Email} » depuis l'adresse {client}. " +
                        "Cette adresse est bloquée 15 minutes pour ce compte (ou le compte lui-même une heure, s'il est visé depuis plusieurs adresses).");
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowDuringForcedChange]
        public async Task<IActionResult> Logout()
        {
            var utilisateur = await _userManager.GetUserAsync(User);
            if (utilisateur != null) await _userManager.UpdateSecurityStampAsync(utilisateur); // every other session of the account falls too
            await _signInManager.SignOutAsync();
            Response.Headers["Clear-Site-Data"] = "\"cache\", \"storage\"";
            await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.Deconnexion,
                utilisateur?.Email ?? "", "Déconnexion."));
            return RedirectToAction(nameof(Login));
        }

        [HttpGet]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        public IActionResult AccessDenied() => View();

        [HttpGet]
        [AllowDuringForcedChange]
        public async Task<IActionResult> ChangePassword() =>
            View(new ChangePasswordViewModel { Impose = await _currentUser.MustChangePasswordAsync() });

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowDuringForcedChange]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> ChangePassword(ChangePasswordViewModel vm)
        {
            var utilisateur = await _userManager.GetUserAsync(User);
            if (utilisateur == null) return Challenge();

            vm.Impose = utilisateur.MustChangePassword;
            if (!ModelState.IsValid) return View(vm);

            bool administrateur = await _userManager.IsInRoleAsync(utilisateur, RoleNames.AdministrateurIT);
            var client = ClientAddress.Normalize(HttpContext.Connection.RemoteIpAddress);
            var limitKey = ClientAddress.RateLimitKey(HttpContext.Connection.RemoteIpAddress);
            if ((administrateur && _adminLimiter.IsBlocked(utilisateur.Id, limitKey)) || await _userManager.IsLockedOutAsync(utilisateur))
            {
                ModelState.AddModelError(string.Empty, "Trop d'échecs : réessayez plus tard.");
                return View(vm);
            }

            if (string.Equals(vm.NouveauMotDePasse, vm.MotDePasseActuel, StringComparison.Ordinal))
            {
                ModelState.AddModelError(nameof(vm.NouveauMotDePasse), "Le nouveau mot de passe doit être différent de l'actuel.");
                return View(vm);
            }

            var resultat = await _userManager.ChangePasswordAsync(utilisateur, vm.MotDePasseActuel, vm.NouveauMotDePasse);
            if (!resultat.Succeeded)
            {
                if (resultat.Errors.Any(e => e.Code == "PasswordMismatch"))
                {
                    // The wrong current password is a guess of the password of a signed-in account (a stolen session): it counts.
                    await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.ConnexionEchouee,
                        utilisateur.Email ?? string.Empty, "Mot de passe actuel incorrect (changement de mot de passe).", ResultatAudit.Echec));

                    if (administrateur)
                    {
                        if (_adminLimiter.RecordFailure(utilisateur.Id, limitKey))
                            await RaiseAdminAlarmAsync(utilisateur, client, "changement de mot de passe");
                    }
                    else
                    {
                        await _userManager.AccessFailedAsync(utilisateur);
                        if (await _userManager.IsLockedOutAsync(utilisateur))
                        {
                            await ApplyRepeatedLockoutAsync(utilisateur);
                            await _userManager.UpdateSecurityStampAsync(utilisateur); // every session of the account falls
                            await _signInManager.SignOutAsync();
                            return RedirectToAction(nameof(Login));
                        }
                    }
                }

                foreach (var erreur in resultat.Errors)
                    ModelState.AddModelError(string.Empty, IdentityErrorMessages.ToFrench(erreur));
                return View(vm);
            }

            utilisateur.MustChangePassword = false;
            utilisateur.InitialPasswordExpiresAt = null; // the person now has their own password
            await _userManager.ResetAccessFailedCountAsync(utilisateur);
            await _userManager.UpdateAsync(utilisateur);
            await _signInManager.RefreshSignInAsync(utilisateur); // the new security stamp keeps THIS session valid

            await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(utilisateur, TypeActionAudit.PasswordChanged,
                utilisateur.Email ?? string.Empty, "Mot de passe modifié par l'utilisateur."));

            TempData["Message"] = "Votre mot de passe a été modifié.";
            return await RedirectionSelonRole(utilisateur);
        }

        // --- Password link (first access, forgotten password, break-glass) -------------------------------
        private const string InvalidLinkMessage =
            "Ce lien n'est plus valide. Demandez un nouveau lien à votre administrateur.";

        // GET with the token in the address: keep it server-side (TempData, protected) and redirect to a clean
        // address, so that the token never stays in the browser history, a referrer or the web server logs.
        [HttpGet]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        [EnableRateLimiting("login")]
        public IActionResult SetPassword(string? userId, string? token)
        {
            if (!string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(token))
            {
                TempData["SetupUserId"] = userId;
                TempData["SetupToken"] = token;
                return RedirectToAction(nameof(SetPassword));
            }

            // TempData hands a GUID-shaped string back as a Guid: read the value as text, whatever its type.
            var storedUser = TempData.Peek("SetupUserId")?.ToString();
            var storedToken = TempData.Peek("SetupToken")?.ToString();
            if (string.IsNullOrEmpty(storedUser) || string.IsNullOrEmpty(storedToken))
            {
                ModelState.AddModelError(string.Empty, InvalidLinkMessage);
                return View(new SetPasswordViewModel());
            }

            return View(new SetPasswordViewModel { UserId = storedUser, Token = storedToken });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> SetPassword(SetPasswordViewModel vm, [FromServices] IPasswordSetupLinkService links)
        {
            if (!ModelState.IsValid) return View(vm);

            var result = await links.CompleteAsync(vm.UserId, vm.Token, vm.NouveauMotDePasse);
            switch (result.Outcome)
            {
                case SetupOutcome.Succeeded:
                    TempData.Remove("SetupUserId");
                    TempData.Remove("SetupToken");
                    TempData["Message"] = "Votre mot de passe a été défini. Vous pouvez vous connecter.";
                    return RedirectToAction(nameof(Login)); // no automatic sign-in

                case SetupOutcome.PasswordRejected:
                    foreach (var error in result.Errors)
                        ModelState.AddModelError(string.Empty, IdentityErrorMessages.ToFrench(error));
                    return View(vm);

                default:
                    // One single answer for expired, already used, replaced, disabled account...
                    ModelState.Clear();
                    ModelState.AddModelError(string.Empty, InvalidLinkMessage);
                    return View(new SetPasswordViewModel());
            }
        }

        // --- Second factor (plan item 1.12) ---------------------------------------------------------------
        private const string MfaRefused = "Code invalide ou compte temporairement bloqué. Vérifiez votre saisie ou réessayez plus tard.";

        [HttpGet]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        public async Task<IActionResult> LoginMfa(string? returnUrl = null)
        {
            if (await _signInManager.GetTwoFactorAuthenticationUserAsync() is null) return RedirectToAction(nameof(Login));
            return View(new LoginMfaViewModel { ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> LoginMfa(LoginMfaViewModel vm) =>
            await SecondStepAsync(vm.Code, vm.ReturnUrl, ModelState.IsValid, View(vm),
                code => _signInManager.TwoFactorAuthenticatorSignInAsync(code, isPersistent: false, rememberClient: false));

        [HttpGet]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        public async Task<IActionResult> LoginRecoveryCode(string? returnUrl = null)
        {
            if (await _signInManager.GetTwoFactorAuthenticationUserAsync() is null) return RedirectToAction(nameof(Login));
            return View(new LoginRecoveryCodeViewModel { ReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : null });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [AllowAnonymous]
        [AllowDuringForcedChange]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> LoginRecoveryCode(LoginRecoveryCodeViewModel vm) =>
            await SecondStepAsync(vm.Code, vm.ReturnUrl, ModelState.IsValid, View(vm),
                code => _signInManager.TwoFactorRecoveryCodeSignInAsync(code), isRecoveryCode: true);

        // Shared by both second steps: reachable only after the right password (Identity's two-factor cookie), counted
        // PER ACCOUNT (never per address) by Identity's own lockout, and bound by the administrator network rule (Q11).
        private async Task<IActionResult> SecondStepAsync(
            string rawCode, string? returnUrl, bool modelValid, IActionResult formAgain,
            Func<string, Task<Microsoft.AspNetCore.Identity.SignInResult>> verify, bool isRecoveryCode = false)
        {
            var user = await _signInManager.GetTwoFactorAuthenticationUserAsync();
            if (user is null) return RedirectToAction(nameof(Login));
            if (!modelValid) return formAgain;

            IActionResult Refuse()
            {
                ModelState.Clear();
                ModelState.AddModelError(string.Empty, MfaRefused);
                return formAgain;
            }

            // The network rule is the administrators' (Q11): a human resources account with a second factor signs in from its own workstation.
            if (await _userManager.IsInRoleAsync(user, RoleNames.AdministrateurIT) && !_adminNetworks.IsAllowed(HttpContext.Connection.RemoteIpAddress))
            {
                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(user, TypeActionAudit.ConnexionEchouee,
                    user.Email ?? string.Empty, "Deuxième facteur refusé : réseau non autorisé.", ResultatAudit.Echec));
                return Refuse();
            }

            bool alreadyLocked = await _userManager.IsLockedOutAsync(user);
            // Recovery codes contain a hyphen that belongs to the code; authenticator codes may be typed with spaces or hyphens.
            var cleaned = isRecoveryCode ? rawCode.Trim() : rawCode.Replace(" ", string.Empty).Replace("-", string.Empty);
            var result = await verify(cleaned);

            // Identity counts a wrong authenticator code but NOT a wrong recovery code: count it here, per account.
            if (isRecoveryCode && !result.Succeeded && !result.IsLockedOut)
            {
                await _userManager.AccessFailedAsync(user);
                if (await _userManager.IsLockedOutAsync(user)) result = Microsoft.AspNetCore.Identity.SignInResult.LockedOut;
            }

            if (result.Succeeded)
            {
                _adminLimiter.Reset(user.Id, ClientAddress.RateLimitKey(HttpContext.Connection.RemoteIpAddress));
                if (user.LockoutCount != 0)
                {
                    user.LockoutCount = 0; // a successful sign-in ends the series of lockouts
                    await _userManager.UpdateAsync(user);
                }

                await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(user, TypeActionAudit.Connexion,
                    user.Email ?? string.Empty, "Connexion réussie (deuxième facteur)."));
                return await RedirectionSelonRole(user, returnUrl);
            }

            await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(user, TypeActionAudit.ConnexionEchouee,
                user.Email ?? string.Empty, "Deuxième facteur incorrect ou compte verrouillé.", ResultatAudit.Echec));

            // The failure that locks the account raises the alarm (once).
            if (result.IsLockedOut && !alreadyLocked)
            {
                // Identity applied its default 15 minutes: a repeat of the lockout lasts twice as long as the previous one.
                await _userManager.SetLockoutEndDateAsync(user, _time.GetUtcNow() + LockoutPolicy.Duration(user.LockoutCount));
                user.LockoutCount++;
                await _userManager.UpdateAsync(user);
                await RaiseAdminAlarmAsync(user, ClientAddress.Normalize(HttpContext.Connection.RemoteIpAddress), "codes du deuxième facteur");
            }

            return Refuse();
        }

        [HttpGet]
        [Authorize(Roles = RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        [AllowDuringMfaEnrollment]
        public async Task<IActionResult> EnrollMfa()
        {
            var user = await _userManager.GetUserAsync(User);
            if (user is null) return Challenge();
            // Once the second factor is on, its key is never shown again: a stolen session must not become a second factor.
            if (await _userManager.GetTwoFactorEnabledAsync(user)) return View(new EnrollMfaViewModel { AlreadyEnabled = true });
            return View(await BuildEnrollmentAsync(user, null));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        [AllowDuringMfaEnrollment]
        [EnableRateLimiting("login")]
        public async Task<IActionResult> EnrollMfa(EnrollMfaViewModel vm)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user is null) return Challenge();
            // Enrolling again would hand out new recovery codes without the password: that goes through MfaController.RenewRecoveryCodes.
            if (await _userManager.GetTwoFactorEnabledAsync(user)) return RedirectToAction(nameof(EnrollMfa));

            string code = (vm.Code ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);
            if (!ModelState.IsValid
                || !await _userManager.VerifyTwoFactorTokenAsync(user, _userManager.Options.Tokens.AuthenticatorTokenProvider, code))
            {
                ModelState.Clear();
                ModelState.AddModelError(nameof(vm.Code), "Code incorrect. Vérifiez l'heure de votre téléphone et réessayez.");
                return View(await BuildEnrollmentAsync(user, null));
            }

            await _userManager.SetTwoFactorEnabledAsync(user, true);
            var recoveryCodes = await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, 10); // regenerated at each enrolment
            await _signInManager.RefreshSignInAsync(user);
            await SafeAudit.RunAsync(_logger, () => _audit.JournaliserAsync(user, TypeActionAudit.MfaEnrolled,
                user.Email ?? string.Empty, "Deuxième facteur activé."));

            var view = await BuildEnrollmentAsync(user, recoveryCodes?.ToList());
            return View(view);
        }

        private async Task<EnrollMfaViewModel> BuildEnrollmentAsync(ApplicationUser user, IReadOnlyList<string>? recoveryCodes)
        {
            var key = await _userManager.GetAuthenticatorKeyAsync(user);
            if (string.IsNullOrEmpty(key))
            {
                await _userManager.ResetAuthenticatorKeyAsync(user);
                key = await _userManager.GetAuthenticatorKeyAsync(user);
            }

            var uri = $"otpauth://totp/GED:{Uri.EscapeDataString(user.Email ?? user.UserName ?? "admin")}?secret={key}&issuer=GED&digits=6";
            using var generator = new QRCoder.QRCodeGenerator();
            using var data = generator.CreateQrCode(uri, QRCoder.QRCodeGenerator.ECCLevel.Q);
            var png = new QRCoder.PngByteQRCode(data).GetGraphic(5);

            return new EnrollMfaViewModel
            {
                SharedKey = string.Join(' ', Enumerable.Range(0, (key!.Length + 3) / 4).Select(i => key.Substring(i * 4, Math.Min(4, key.Length - i * 4)))),
                QrCodeDataUri = "data:image/png;base64," + Convert.ToBase64String(png),
                RecoveryCodes = recoveryCodes
            };
        }

        private async Task<IActionResult> RedirectionSelonRole(ApplicationUser utilisateur, string? returnUrl = null)
        {
            // Only a local address is ever followed ("//evil.com" and absolute URLs are ignored).
            if (Url.IsLocalUrl(returnUrl))
                return LocalRedirect(returnUrl);

            if (await _userManager.IsInRoleAsync(utilisateur, RoleNames.AdministrateurIT))
                return RedirectToAction("Index", "Supervision"); // Sprint 4 : tableau de bord de supervision

            // Human resources start on the notes de service (code NSE), then on any other space they manage.
            if (await _userManager.IsInRoleAsync(utilisateur, RoleNames.HumanResources))
            {
                var managedSlug = await _context.TypesDocument.AsNoTracking()
                    .Where(t => t.EstEspaceDedie && t.ManagedByHumanResources)
                    .OrderBy(t => t.CodeReference == "NSE" ? 0 : 1).ThenBy(t => t.DateCreation).ThenBy(t => t.Nom)
                    .Select(t => t.Slug)
                    .FirstOrDefaultAsync();
                if (managedSlug != null) return LocalRedirect($"/espace/{managedSlug}");
            }

            // Editeur and AgentBancaire: the first dedicated space found in the database (the oldest one, so the
            // historical "notes de service" stays first); the generic document list when there is none.
            var slug = await _context.TypesDocument.AsNoTracking()
                .Where(t => t.EstEspaceDedie)
                .OrderBy(t => t.DateCreation).ThenBy(t => t.Nom)
                .Select(t => t.Slug)
                .FirstOrDefaultAsync();

            return slug == null
                ? RedirectToAction("Index", "Documents")
                : LocalRedirect($"/espace/{slug}");
        }
    }
}