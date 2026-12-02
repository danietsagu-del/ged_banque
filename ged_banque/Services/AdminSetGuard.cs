using ged_banque.Models.Enums;
using ged_banque.Data;
using ged_banque.Models;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>
/// Who counts as a USABLE administrator: active, in the AdministrateurIT role, with a password set. (Once the
/// two-factor step exists, it must be enabled too.) Every action that removes an administrator runs under the
/// "admin-set" application lock, then re-reads the author and the target and checks these rules.
/// </summary>
public static class AdminSetGuard
{
    public const string LockName = "admin-set";

    public static IQueryable<ApplicationUser> UsableAdministrators(ApplicationDbContext db, bool requireMfa = false)
    {
        var adminRole = db.Roles.Where(r => r.Name == RoleNames.AdministrateurIT).Select(r => r.Id);
        return db.Users.Where(u => u.EstActif && u.PasswordHash != null && (!requireMfa || u.TwoFactorEnabled)
                                   && db.UserRoles.Any(ur => ur.UserId == u.Id && adminRole.Contains(ur.RoleId)));
    }

    public static Task<bool> IsUsableAdministratorAsync(ApplicationDbContext db, string userId, bool requireMfa = false, CancellationToken ct = default) =>
        UsableAdministrators(db, requireMfa).AsNoTracking().AnyAsync(u => u.Id == userId, ct);

    /// <summary>True when at least one usable administrator other than <paramref name="removedUserId"/> would remain.</summary>
    public static Task<bool> AnotherUsableAdministratorRemainsAsync(ApplicationDbContext db, string removedUserId, bool requireMfa = false, CancellationToken ct = default) =>
        UsableAdministrators(db, requireMfa).AsNoTracking().AnyAsync(u => u.Id != removedUserId, ct);
}
