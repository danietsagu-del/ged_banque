using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Security;

/// <summary>Finds accounts whose password hash matches the leaked password and removes that password.</summary>
public interface ILeakedPasswordScanner
{
    /// <summary>Checks every administrator (run at each start). Returns the number of accounts neutralized.</summary>
    Task<int> NeutralizeAdministratorsAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks every account, in batches (one-off command, outside opening hours). Returns the number neutralized.</summary>
    Task<int> NeutralizeAllAccountsAsync(int batchSize = 200, CancellationToken cancellationToken = default);
}

public sealed class LeakedPasswordScanner(
    ApplicationDbContext context,
    UserManager<ApplicationUser> users,
    TimeProvider time,
    ILogger<LeakedPasswordScanner> logger) : ILeakedPasswordScanner
{
    public async Task<int> NeutralizeAdministratorsAsync(CancellationToken cancellationToken = default)
    {
        var administrators = await users.GetUsersInRoleAsync(RoleNames.AdministrateurIT);
        int neutralized = 0;
        foreach (var administrator in administrators)
            if (await NeutralizeIfLeakedAsync(administrator, cancellationToken))
                neutralized++;

        return neutralized;
    }

    public async Task<int> NeutralizeAllAccountsAsync(int batchSize = 200, CancellationToken cancellationToken = default)
    {
        int neutralized = 0;
        string lastId = string.Empty;

        while (true)
        {
            // Keyset paging on the primary key: each batch is a fresh, short query.
            var batch = await context.Users
                .Where(u => u.PasswordHash != null && string.Compare(u.Id, lastId) > 0)
                .OrderBy(u => u.Id)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0) break;

            foreach (var user in batch)
                if (await NeutralizeIfLeakedAsync(user, cancellationToken))
                    neutralized++;

            lastId = batch[^1].Id;
            context.ChangeTracker.Clear();
        }

        return neutralized;
    }

    private async Task<bool> NeutralizeIfLeakedAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(user.PasswordHash)) return false;

        var verdict = users.PasswordHasher.VerifyHashedPassword(user, user.PasswordHash, LeakedCredentials.AdminPassword);
        if (verdict == PasswordVerificationResult.Failed) return false;

        var removed = await users.RemovePasswordAsync(user);
        if (!removed.Succeeded)
            throw new InvalidOperationException(
                "The leaked password could not be removed: " + string.Join(", ", removed.Errors.Select(e => e.Code)));

        await users.UpdateSecurityStampAsync(user); // every open session of the account falls
        user.MustChangePassword = true;
        await users.UpdateAsync(user);

        var employeId = await context.Employes.AsNoTracking()
            .Where(e => e.UtilisateurId == user.Id).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(cancellationToken);
        context.AnomaliesLog.Add(new AnomalieLog
        {
            TypeAnomalie = TypeAnomalie.LeakedPasswordRemoved,
            Description = $"Le mot de passe divulgué a été supprimé du compte « {user.Email} » : un lien de définition est nécessaire.",
            DateHeure = time.GetLocalNow().DateTime,
            EstResolue = false,
            EmployeId = employeId
        });
        await context.SaveChangesAsync(cancellationToken);

        logger.LogCritical("The leaked password was found on account {UserId} and has been removed; the account needs a password link.", user.Id);
        return true;
    }
}
