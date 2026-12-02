
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ged_banque.Options;
using ged_banque.Services;
using Microsoft.Extensions.Options;
using ged_banque.Security;

namespace ged_banque.Controllers
{
    [Authorize]
    public class UserController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IGenerateurMatricule _generateurMatricule;
        private readonly ICurrentUser _currentUser;
        private readonly IAccessRequestLifecycle _lifecycle;
        private readonly IPasswordSetupLinkService _links;
        private readonly IAuditService _audit;
        private readonly IFileCourriels _mailQueue;
        private readonly EmailOptions _email;
        private readonly SecurityOptions _security;
        private readonly TimeProvider _time;

        public UserController(ApplicationDbContext context, UserManager<ApplicationUser> userManager,
            IGenerateurMatricule generateurMatricule, ICurrentUser currentUser,
            IAccessRequestLifecycle lifecycle, IPasswordSetupLinkService links, IAuditService audit,
            IOptions<EmailOptions> email, TimeProvider time, IFileCourriels mailQueue, IOptions<SecurityOptions> security)
        {
            _security = security.Value;
            _mailQueue = mailQueue;
            _lifecycle = lifecycle;
            _links = links;
            _audit = audit;
            _email = email.Value;
            _time = time;
            _currentUser = currentUser;
            _context = context;
            _userManager = userManager;
            _generateurMatricule = generateurMatricule;
        }


        // Accounts are managed by administrators only (an editor no longer creates or lists accounts).
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Index()
        {
            var now = _time.GetLocalNow().DateTime;
            var nowUtc = _time.GetUtcNow();

            // One query: the role comes from a join, not from one UserManager call per account.
            var rows = await _context.Employes.AsNoTracking()
                .Select(e => new
                {
                    e.Id, e.Matricule, e.Prenom, e.Nom,
                    Email = e.Utilisateur.Email,
                    Direction = e.Direction.Nom,
                    e.Utilisateur.EstActif,
                    e.Utilisateur.InitialPasswordExpiresAt,
                    e.Utilisateur.TwoFactorEnabled,
                    e.Utilisateur.LockoutEnd,
                    Role = (from ur in _context.UserRoles
                            join r in _context.Roles on ur.RoleId equals r.Id
                            where ur.UserId == e.UtilisateurId
                            select r.Name).FirstOrDefault()
                })
                .ToListAsync();

            var vm = rows.Select(r => new EmployeListItemViewModel
            {
                Id = r.Id,
                Matricule = r.Matricule,
                NomComplet = $"{r.Prenom} {r.Nom}",
                Email = r.Email ?? string.Empty,
                Role = r.Role ?? string.Empty,
                Direction = r.Direction,
                EstActif = r.EstActif,
                MfaActive = r.TwoFactorEnabled,
                LockedOut = r.LockoutEnd is { } lockoutEnd && lockoutEnd > nowUtc,
                OnInitialPassword = r.InitialPasswordExpiresAt is not null,
                InitialPasswordExpired = r.InitialPasswordExpiresAt is { } expires && expires <= now
            }).ToList();

            return View(vm);
        }

        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Create()
        {
            var vm = new CreateEmployeViewModel
            {
                DirectionsDisponibles = await _context.Directions.ToListAsync(),
                RolesDisponibles = CreatableRoles
            };
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Create(CreateEmployeViewModel vm)
        {
            var subject = await _currentUser.GetSubjectAsync();
            var author = await _currentUser.GetEmployeAsync();
            if (subject is null || author is null) return Forbid();

            if (!CreatableRoles.Contains(vm.Role))
                ModelState.AddModelError(nameof(vm.Role), "Rôle non autorisé.");
            if (!await _context.Directions.AnyAsync(d => d.Id == vm.DirectionId))
                ModelState.AddModelError(nameof(vm.DirectionId), "Direction inconnue.");

            if (await _userManager.FindByEmailAsync(vm.Email) != null)
                ModelState.AddModelError(nameof(vm.Email), subject.IsAdmin
                    ? "Cette adresse est déjà utilisée par un autre compte."
                    : "Ce compte ne peut pas être créé avec cette adresse."); // an editor must not learn that an account exists

            if (!ModelState.IsValid)
            {
                vm.DirectionsDisponibles = await _context.Directions.ToListAsync();
                vm.RolesDisponibles = CreatableRoles;
                return View(vm);
            }

            // One transaction: account, role, matricule, employee. Any refusal rolls everything back.
            ApplicationUser created = null!;
            string matricule = null!;
            await AmbientTransaction.RunAsync(_context, async () =>
            {
                created = new ApplicationUser
                {
                    UserName = vm.Email, Email = vm.Email, EmailConfirmed = true, EstActif = true,
                    MustChangePassword = true // no password: the person chooses it through the link
                };
                Check(await _userManager.CreateAsync(created));
                Check(await _userManager.AddToRoleAsync(created, vm.Role));

                matricule = await _generateurMatricule.GenererAsync();
                _context.Employes.Add(new Employe
                {
                    Matricule = matricule, Nom = vm.Nom, Prenom = vm.Prenom, UtilisateurId = created.Id,
                    DirectionId = vm.DirectionId, CreeParEmployeId = author.Id
                });
                await _context.SaveChangesAsync();
                await _audit.JournaliserAsync(author, TypeActionAudit.AccountCreated, created.Email!,
                    $"Compte créé ({vm.Role}), matricule {matricule}, par {author.Matricule}.");
            });

            string message = $"Compte créé. Matricule attribué : {matricule}. ";
            if (_email.Active)
            {
                await _links.SendByEmailAsync(created);
                message += "Un lien de définition du mot de passe a été envoyé par e-mail.";
            }
            else if (subject.IsAdmin)
            {
                TempData["LienUnique"] = (await _links.IssueAsync(created, SetupLinkChannel.Screen)).Url;
                message += "L'envoi d'e-mails est désactivé : le lien est affiché ci-dessous, une seule fois.";
            }
            else
            {
                message += "L'envoi d'e-mails est désactivé : demandez à un administrateur de remettre le lien.";
            }

            TempData["Message"] = message;
            return RedirectToAction(nameof(Index));
        }

        // The profile is read-only: name and address are managed by administrators, the password through its own page.
        public async Task<IActionResult> EditProfile()
        {
            var utilisateur = await _userManager.GetUserAsync(User);
            var employe = await _currentUser.GetEmployeAsync();
            if (utilisateur is null || employe is null) return Forbid();

            return View(new EditProfileViewModel { Nom = employe.Nom, Prenom = employe.Prenom, Email = utilisateur.Email ?? string.Empty });
        }

        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Edit(Guid employeId)
        {
            var (subject, target) = await ResolveAsync(employeId);
            if (subject is null || target is null || !MayManage(subject, target)) return NotFound();

            return View(new EditAccountViewModel
            {
                EmployeId = employeId, Nom = target.Employe.Nom, Prenom = target.Employe.Prenom, Email = target.User.Email ?? string.Empty,
                DirectionId = target.Employe.DirectionId,
                Role = (await _userManager.GetRolesAsync(target.User)).FirstOrDefault() ?? RoleNames.AgentBancaire,
                DirectionsDisponibles = await _context.Directions.OrderBy(d => d.Nom).ToListAsync(),
                RolesDisponibles = [RoleNames.AdministrateurIT, RoleNames.Editeur, RoleNames.HumanResources, RoleNames.AgentBancaire]
            });
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Edit(EditAccountViewModel vm)
        {
            var (subject, target) = await ResolveAsync(vm.EmployeId);
            if (subject is null || target is null || !MayManage(subject, target)) return NotFound();

            string[] roles = [RoleNames.AdministrateurIT, RoleNames.Editeur, RoleNames.HumanResources, RoleNames.AgentBancaire];
            if (!roles.Contains(vm.Role)) ModelState.AddModelError(nameof(vm.Role), "Rôle non autorisé.");
            if (!await _context.Directions.AnyAsync(d => d.Id == vm.DirectionId)) ModelState.AddModelError(nameof(vm.DirectionId), "Direction inconnue.");
            var other = await _userManager.FindByEmailAsync(vm.Email);
            if (other != null && other.Id != target.User.Id) ModelState.AddModelError(nameof(vm.Email), "Cette adresse est déjà utilisée par un autre compte.");
            if (!ModelState.IsValid)
            {
                vm.DirectionsDisponibles = await _context.Directions.OrderBy(d => d.Nom).ToListAsync();
                vm.RolesDisponibles = roles.ToList();
                return View(vm);
            }

            bool adminInvolved = target.IsAdministrator || vm.Role == RoleNames.AdministrateurIT;
            string? oldEmail = target.User.Email;
            bool promoted = !target.IsAdministrator && vm.Role == RoleNames.AdministrateurIT;
            if (AccountChangeRules.PromotionWaitsForTheAddress(promoted, oldEmail, vm.Email, target.User.EmailChangedAt, _time.GetLocalNow().DateTime))
                return Back(AccountChangeRules.PromotionRefused, error: true);
            bool roleChanged = !(await _userManager.IsInRoleAsync(target.User, vm.Role));

            await using var transaction = await _context.Database.BeginTransactionAsync();
            if (adminInvolved)
            {
                await SqlAppLock.AcquireAsync(_context, AdminSetGuard.LockName);
                _context.ChangeTracker.Clear();
                if (!await AdminSetGuard.IsUsableAdministratorAsync(_context, subject.UserId, _security.AdminMfaRequired))
                    return Back("Votre compte administrateur n'est plus utilisable : action refusée.", error: true);
                target = (await LoadTargetAsync(vm.EmployeId))!;
                // Checked again on the reloaded account: an address changed by a parallel edit since the first check counts too.
                if (AccountChangeRules.PromotionWaitsForTheAddress(promoted, target.User.Email, vm.Email, target.User.EmailChangedAt, _time.GetLocalNow().DateTime))
                    return Back(AccountChangeRules.PromotionRefused, error: true);
                bool demoted = target.IsAdministrator && vm.Role != RoleNames.AdministrateurIT;
                if (demoted && !await AdminSetGuard.AnotherUsableAdministratorRemainsAsync(_context, target.User.Id, _security.AdminMfaRequired))
                    return Back("Impossible : il doit rester au moins un autre administrateur utilisable.", error: true);
            }

            bool emailChanged = !string.Equals(oldEmail, vm.Email, StringComparison.OrdinalIgnoreCase);
            bool directionChanged = target.Employe.DirectionId != vm.DirectionId;

            target.Employe.Nom = vm.Nom;
            target.Employe.Prenom = vm.Prenom;
            target.Employe.DirectionId = vm.DirectionId;

            if (roleChanged)
            {
                foreach (var role in await _userManager.GetRolesAsync(target.User)) Check(await _userManager.RemoveFromRoleAsync(target.User, role));
                Check(await _userManager.AddToRoleAsync(target.User, vm.Role));
            }

            if (emailChanged)
            {
                Check(await _userManager.SetEmailAsync(target.User, vm.Email));
                Check(await _userManager.SetUserNameAsync(target.User, vm.Email));
                target.User.EmailChangedAt = _time.GetLocalNow().DateTime;
                // A link in flight is cancelled with the old address.
                target.User.SetupLinkExpiresAt = null; target.User.SetupLinkIssuedAt = null;
                target.User.SetupLinkUsedAt = null; target.User.SetupLinkTokenHash = null;
            }

            if (promoted)
            {
                // A promotion is treated like a reset of the second factor: the old password is removed, the person
                // chooses a new one through a link.
                if (await _userManager.HasPasswordAsync(target.User)) Check(await _userManager.RemovePasswordAsync(target.User));
                target.User.MustChangePassword = true;
            }

            Check(await _userManager.UpdateAsync(target.User));
            if (roleChanged || directionChanged || emailChanged || promoted)
                Check(await _userManager.UpdateSecurityStampAsync(target.User)); // every session of the account falls
            await _context.SaveChangesAsync();

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.AccountUpdated, target.User.Email ?? string.Empty,
                $"Compte modifié (rôle : {vm.Role}{(roleChanged ? ", changé" : "")}{(directionChanged ? ", direction changée" : "")}{(emailChanged ? ", adresse changée" : "")}).");
            await transaction.CommitAsync();

            if (emailChanged && !string.IsNullOrWhiteSpace(oldEmail))
                await _mailQueue.EnfilerAsync(oldEmail, "[GED] L'adresse de votre compte a été modifiée",
                    "L'adresse e-mail de votre compte GED vient d'être modifiée par un administrateur. Si vous n'êtes pas à l'origine de cette demande, prévenez immédiatement la sécurité.");

            if (promoted)
            {
                if (_email.Active) await _links.SendByEmailAsync(target.User);
                else TempData["LienUnique"] = (await _links.IssueAsync(target.User, SetupLinkChannel.Screen)).Url;
            }

            return Back("Compte modifié.");
        }

        // --- Account actions (plan item 1.3) ---------------------------------------------------------------
        // Every action is for administrators only, and nobody acts on themselves.

        private sealed record Target(Employe Employe, ApplicationUser User, bool IsAdministrator, bool IsHumanResources);

        private async Task<Target?> LoadTargetAsync(Guid employeId)
        {
            var employe = await _context.Employes.Include(e => e.Utilisateur).FirstOrDefaultAsync(e => e.Id == employeId);
            if (employe is null) return null;
            var roles = await _userManager.GetRolesAsync(employe.Utilisateur);
            return new Target(employe, employe.Utilisateur, roles.Contains(RoleNames.AdministrateurIT),
                roles.Contains(RoleNames.HumanResources));
        }

        // Administrators only, never on oneself (an editor no longer manages accounts).
        private static bool MayManage(AccessSubject subject, Target target) =>
            subject.IsAdmin && subject.UserId != target.User.Id;

        private IActionResult Back(string? message = null, bool error = false)
        {
            if (message != null) TempData[error ? "Erreur" : "Message"] = message;
            return RedirectToAction(nameof(Index));
        }

        private async Task<(AccessSubject? Subject, Target? Target)> ResolveAsync(Guid employeId)
        {
            var subject = await _currentUser.GetSubjectAsync();
            if (subject is null || !subject.IsAdmin) return (null, null);
            return (subject, await LoadTargetAsync(employeId));
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Deactivate(Guid employeId)
        {
            var (subject, target) = await ResolveAsync(employeId);
            if (subject is null || target is null || !MayManage(subject, target)) return NotFound();

            await using var transaction = await _context.Database.BeginTransactionAsync();
            await SqlAppLock.AcquireAsync(_context, AdminSetGuard.LockName);

            // After the lock: author and target are READ AGAIN. The author must still be a usable administrator and one
            // other usable administrator must remain.
            _context.ChangeTracker.Clear();
            if (!await AdminSetGuard.IsUsableAdministratorAsync(_context, subject.UserId, _security.AdminMfaRequired))
                return Back("Votre compte administrateur n'est plus utilisable : action refusée.", error: true);
            target = (await LoadTargetAsync(employeId))!;
            if (target.IsAdministrator && !await AdminSetGuard.AnotherUsableAdministratorRemainsAsync(_context, target.User.Id, _security.AdminMfaRequired))
                return Back("Impossible : il doit rester au moins un autre administrateur utilisable.", error: true);

            target.User.EstActif = false;
            Check(await _userManager.UpdateAsync(target.User));
            Check(await _userManager.UpdateSecurityStampAsync(target.User)); // every session of the account falls
            await _lifecycle.CloseForUserAsync(target.User.Id, "Compte désactivé");
            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.AccountDeactivated,
                target.User.Email ?? string.Empty, "Compte désactivé ; demandes d'accès clôturées.");
            await transaction.CommitAsync();

            return Back("Compte désactivé. Ses demandes d'accès ont été clôturées.");
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Reactivate(Guid employeId)
        {
            var (subject, target) = await ResolveAsync(employeId);
            if (subject is null || target is null || !MayManage(subject, target)) return NotFound();

            target.User.EstActif = true;
            target.User.LockoutCount = 0; // a fresh start: the next lockout lasts the first duration again
            Check(await _userManager.ResetAccessFailedCountAsync(target.User));
            Check(await _userManager.SetLockoutEndDateAsync(target.User, null));
            Check(await _userManager.UpdateAsync(target.User));
            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.AccountReactivated,
                target.User.Email ?? string.Empty, "Compte réactivé (rien n'est restauré).");

            return Back("Compte réactivé. Les anciennes demandes d'accès ne sont pas restaurées.");
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Unlock(Guid employeId)
        {
            var (subject, target) = await ResolveAsync(employeId);
            if (subject is null || target is null || !MayManage(subject, target)) return NotFound();

            target.User.LockoutCount = 0; // the series of lockouts ends: the next one lasts the first duration again
            Check(await _userManager.SetLockoutEndDateAsync(target.User, null));
            Check(await _userManager.ResetAccessFailedCountAsync(target.User));
            Check(await _userManager.UpdateAsync(target.User));
            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.AccountUnlocked,
                target.User.Email ?? string.Empty, "Compte déverrouillé.");

            return Back("Compte déverrouillé.");
        }

        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> SendSetupLink(Guid employeId)
        {
            var (subject, target) = await ResolveAsync(employeId);
            if (subject is null || target is null || !MayManage(subject, target)) return NotFound();
            if (!target.User.EstActif) return Back("Le compte est désactivé.", error: true);

            // An administrator whose address changed in the last 24 hours gets no link: the change could be hostile.
            if (target.IsAdministrator && target.User.EmailChangedAt is { } changed
                && changed > _time.GetLocalNow().DateTime.AddHours(-24))
                return Back("L'adresse de cet administrateur a changé il y a moins de 24 heures : aucun lien ne peut être envoyé.", error: true);

            if (_email.Active)
            {
                await _links.SendByEmailAsync(target.User);
                return Back("Un lien de définition du mot de passe a été envoyé par e-mail (24 h).");
            }

            // E-mail is off (Development/Testing only): the link is shown ONCE to the administrator, valid 1 hour, never logged.
            var link = await _links.IssueAsync(target.User, SetupLinkChannel.Screen);
            TempData["LienUnique"] = link.Url;
            return Back($"Lien valable jusqu'au {link.ExpiresAt:HH:mm} (affiché une seule fois).");
        }

        // Another administrator loses their password AND their authenticator; the link is their only way back.
        [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> ResetMfa(Guid employeId)
        {
            var (subject, target) = await ResolveAsync(employeId);
            if (subject is null || target is null || !(target.IsAdministrator || target.IsHumanResources)
                || !MayManage(subject, target)) return NotFound();

            if (target.User.EmailChangedAt is { } changed && changed > _time.GetLocalNow().DateTime.AddHours(-24))
                return Back("L'adresse de ce compte a changé il y a moins de 24 heures : remise à zéro refusée.", error: true);

            await using var transaction = await _context.Database.BeginTransactionAsync();
            await SqlAppLock.AcquireAsync(_context, AdminSetGuard.LockName);
            _context.ChangeTracker.Clear();
            if (!await AdminSetGuard.IsUsableAdministratorAsync(_context, subject.UserId, _security.AdminMfaRequired))
                return Back("Votre compte administrateur n'est plus utilisable : action refusée.", error: true);

            var reloaded = (await LoadTargetAsync(employeId))!;
            var user = reloaded.User;
            // Only an administrator's reset can leave the application without a usable administrator.
            if (reloaded.IsAdministrator && !await AdminSetGuard.AnotherUsableAdministratorRemainsAsync(_context, user.Id, _security.AdminMfaRequired))
                return Back("Impossible : il doit rester au moins un autre administrateur utilisable.", error: true);

            if (await _userManager.HasPasswordAsync(user)) Check(await _userManager.RemovePasswordAsync(user));
            Check(await _userManager.ResetAuthenticatorKeyAsync(user));
            Check(await _userManager.SetTwoFactorEnabledAsync(user, false));
            user.MustChangePassword = true;
            Check(await _userManager.UpdateAsync(user));
            Check(await _userManager.UpdateSecurityStampAsync(user));
            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.MfaReset, user.Email ?? string.Empty,
                "Mot de passe supprimé et deuxième facteur réinitialisé.");
            await transaction.CommitAsync();

            if (_email.Active) await _links.SendByEmailAsync(user);
            else TempData["LienUnique"] = (await _links.IssueAsync(user, SetupLinkChannel.Screen)).Url;
            return Back("Deuxième facteur réinitialisé : un lien de définition du mot de passe a été émis.");
        }

        private static void Check(IdentityResult result)
        {
            if (!result.Succeeded)
                throw new InvalidOperationException("Identity refused a step: " + string.Join(", ", result.Errors.Select(e => e.Code)));
        }

        // The roles an administrator may give to a new account (administrators are created by the emergency command).
        private static readonly List<string> CreatableRoles = [RoleNames.Editeur, RoleNames.HumanResources, RoleNames.AgentBancaire];
    }
}


