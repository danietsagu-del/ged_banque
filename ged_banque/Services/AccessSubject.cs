using System.Security.Claims;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>
/// Who is asking, as far as access decisions are concerned: loaded from the DATABASE (roles, direction, active
/// flag), never from the cookie. A role or direction change therefore takes effect on the next request instead of
/// when the cookie is next refreshed. It describes the signed-in user OR any other user (the requester of an access
/// request, the recipient of a notification).
/// </summary>
public sealed class AccessSubject
{
    public required string UserId { get; init; }
    public Guid? EmployeId { get; init; }
    public Guid? DirectionId { get; init; }
    public bool IsActive { get; init; }
    public IReadOnlySet<string> Roles { get; init; } = new HashSet<string>();

    public bool IsAdmin => Roles.Contains(RoleNames.AdministrateurIT);
    public bool IsEditor => Roles.Contains(RoleNames.Editeur);
    public bool IsAgent => Roles.Contains(RoleNames.AgentBancaire);
    public bool IsHumanResources => Roles.Contains(RoleNames.HumanResources);

    /// <summary>A non-administrator needs an Employe (and so a direction) to be allowed anything.</summary>
    public bool HasEmploye => EmployeId.HasValue && DirectionId.HasValue;

    /// <summary>Active, and either an administrator or an employee attached to a direction.</summary>
    public bool MayAccessDocuments => IsActive && (IsAdmin || HasEmploye);
}

public interface IAccessSubjectLoader
{
    /// <summary>Null when the user does not exist.</summary>
    Task<AccessSubject?> LoadAsync(string userId, CancellationToken cancellationToken = default);
}

public sealed class AccessSubjectLoader(ApplicationDbContext db) : IAccessSubjectLoader
{
    public async Task<AccessSubject?> LoadAsync(string userId, CancellationToken cancellationToken = default)
    {
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.EstActif })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null) return null;

        var employe = await db.Employes.AsNoTracking()
            .Where(e => e.UtilisateurId == userId)
            .Select(e => new { e.Id, e.DirectionId })
            .FirstOrDefaultAsync(cancellationToken);

        var roles = await (from ur in db.UserRoles
                           join r in db.Roles on ur.RoleId equals r.Id
                           where ur.UserId == userId && r.Name != null
                           select r.Name!).ToListAsync(cancellationToken);

        return new AccessSubject
        {
            UserId = userId,
            EmployeId = employe?.Id,
            DirectionId = employe?.DirectionId,
            IsActive = user.EstActif,
            Roles = roles.ToHashSet()
        };
    }
}

/// <summary>The signed-in user, read from the database once per request (never from the cookie roles).</summary>
public interface ICurrentUser
{
    string? UserId { get; }
    Task<AccessSubject?> GetSubjectAsync();

    /// <summary>The Employe row, without tracking (audit only needs its Id and names).</summary>
    Task<Employe?> GetEmployeAsync();

    Task<bool> TwoFactorEnabledAsync();

    /// <summary>Read from the database on each request (never from the cookie).</summary>
    Task<bool> MustChangePasswordAsync();
}

public sealed class CurrentUser(
    IHttpContextAccessor httpContext, ApplicationDbContext db, IAccessSubjectLoader loader) : ICurrentUser
{
    private Task<AccessSubject?>? _subject;
    private Task<Employe?>? _employe;

    public string? UserId => httpContext.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);

    public Task<AccessSubject?> GetSubjectAsync() =>
        _subject ??= UserId is null ? Task.FromResult<AccessSubject?>(null) : loader.LoadAsync(UserId);

    public Task<Employe?> GetEmployeAsync() =>
        _employe ??= UserId is null
            ? Task.FromResult<Employe?>(null)
            : db.Employes.AsNoTracking().FirstOrDefaultAsync(e => e.UtilisateurId == UserId);

    public async Task<bool> TwoFactorEnabledAsync() =>
        UserId is not null && await db.Users.AsNoTracking().Where(u => u.Id == UserId).Select(u => u.TwoFactorEnabled).FirstOrDefaultAsync();

    private Task<bool>? _mustChangePassword;

    public Task<bool> MustChangePasswordAsync() =>
        _mustChangePassword ??= UserId is null
            ? Task.FromResult(false)
            : db.Users.AsNoTracking().Where(u => u.Id == UserId).Select(u => u.MustChangePassword).FirstOrDefaultAsync();
}
