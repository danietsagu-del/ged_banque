using System.Security.Cryptography;
using System.Text;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>How a link reaches its owner. The channel sets the lifetime: a link sent by e-mail lives longer than one shown on a screen.</summary>
public enum SetupLinkChannel
{
    /// <summary>Sent by e-mail: valid 24 hours (the maximum the Identity token allows).</summary>
    Email,

    /// <summary>Displayed on a screen or a console: valid 1 hour.</summary>
    Screen
}

public sealed record IssuedLink(string Url, DateTime ExpiresAt);

public enum SetupOutcome
{
    Succeeded,

    /// <summary>Expired, already used, replaced, account disabled, token or stamp no longer valid: one single answer.</summary>
    InvalidLink,

    /// <summary>The link is fine but the chosen password was refused (policy, leaked value): the link stays usable.</summary>
    PasswordRejected
}

public sealed record SetupResult(SetupOutcome Outcome, IReadOnlyList<IdentityError> Errors);

/// <summary>Issues and redeems the links that let a user choose their password (first access, forgotten password, break-glass).</summary>
public interface IPasswordSetupLinkService
{
    /// <summary>Issues a link and overwrites the tracking columns: the previous link stops working. The URL is never logged.</summary>
    Task<IssuedLink> IssueAsync(ApplicationUser user, SetupLinkChannel channel, CancellationToken cancellationToken = default);

    /// <summary>Issues a 24-hour link and queues an e-mail carrying it (the body is emptied when the link expires).</summary>
    Task<IssuedLink> SendByEmailAsync(ApplicationUser user, CancellationToken cancellationToken = default);

    Task<SetupResult> CompleteAsync(string userId, string token, string newPassword, CancellationToken cancellationToken = default);
}

public sealed class PasswordSetupLinkService(
    ApplicationDbContext context,
    UserManager<ApplicationUser> users,
    IPublicLinkBuilder links,
    IFileCourriels mailQueue,
    IAuditService audit,
    TimeProvider time,
    ILogger<PasswordSetupLinkService> logger) : IPasswordSetupLinkService
{
    private static readonly TimeSpan EmailLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan ScreenLifetime = TimeSpan.FromHours(1);

    public async Task<IssuedLink> IssueAsync(ApplicationUser user, SetupLinkChannel channel, CancellationToken cancellationToken = default)
    {
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var now = time.GetLocalNow().DateTime;
        var expires = now + (channel == SetupLinkChannel.Email ? EmailLifetime : ScreenLifetime);
        var hash = Hash(token);

        // Overwrites the four columns at once: whatever link was issued before is refused from now on, even if its
        // Identity token is still valid.
        await context.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.SetupLinkIssuedAt, now)
            .SetProperty(u => u.SetupLinkExpiresAt, expires)
            .SetProperty(u => u.SetupLinkUsedAt, (DateTime?)null)
            .SetProperty(u => u.SetupLinkTokenHash, hash), cancellationToken);

        // A new link voids the previous e-mail: its body is emptied (and an unsent one abandoned).
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            var recipient = user.Email;
            await context.CourrielsSortants
                .Where(c => c.Destinataire == recipient && c.CorpsExpireLe != null && c.Statut == StatutCourriel.EnAttente)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Statut, StatutCourriel.Echec).SetProperty(c => c.DerniereErreur, "Remplacé par un nouveau lien."), cancellationToken);
            await context.CourrielsSortants
                .Where(c => c.Destinataire == recipient && c.CorpsExpireLe != null && c.Statut != StatutCourriel.EnCours)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Corps, string.Empty), cancellationToken);
        }

        var url = links.Build("/Account/SetPassword", new Dictionary<string, string?> { ["userId"] = user.Id, ["token"] = token });
        return new IssuedLink(url, expires);
    }

    public async Task<IssuedLink> SendByEmailAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(user.Email))
            throw new InvalidOperationException("The account has no e-mail address.");

        var link = await IssueAsync(user, SetupLinkChannel.Email, cancellationToken);

        var body =
            "Bonjour,\n\n" +
            "Un lien vous permet de définir votre mot de passe pour accéder à la GED. " +
            $"Il est valable jusqu'au {link.ExpiresAt:dd/MM/yyyy} à {link.ExpiresAt:HH:mm}, et ne peut servir qu'une seule fois :\n\n" +
            $"{link.Url}\n\n" +
            "Si vous n'êtes pas à l'origine de cette demande, ignorez ce message et prévenez l'administrateur.";

        await mailQueue.EnfilerAsync(user.Email, "[GED] Définir votre mot de passe", body,
            notificationId: null, ct: cancellationToken, corpsExpireLe: link.ExpiresAt);

        await SafeAudit.RunAsync(logger, () => audit.JournaliserAsync(user, TypeActionAudit.PasswordResetSent,
            user.Email, "Lien de définition de mot de passe envoyé par e-mail (24 h)."));
        return link;
    }

    public async Task<SetupResult> CompleteAsync(string userId, string token, string newPassword, CancellationToken cancellationToken = default)
    {
        var invalid = new SetupResult(SetupOutcome.InvalidLink, []);
        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(token)) return invalid;

        var now = time.GetLocalNow().DateTime;
        var hash = Hash(token);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        // Atomic reservation: only one caller can flip SetupLinkUsedAt, and only while the link is current, unexpired
        // and carries THIS token. Two simultaneous submissions: one row for the first, none for the second.
        var reserved = await context.Users
            .Where(u => u.Id == userId && u.EstActif && u.SetupLinkUsedAt == null
                        && u.SetupLinkExpiresAt > now && u.SetupLinkTokenHash == hash)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SetupLinkUsedAt, now), cancellationToken);
        if (reserved != 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return invalid;
        }

        // Fresh read after the reservation (the reservation bypassed the change tracker).
        context.ChangeTracker.Clear();
        var user = await users.FindByIdAsync(userId);
        if (user is null || !user.EstActif)
        {
            await transaction.RollbackAsync(cancellationToken);
            return invalid;
        }

        var reset = await users.ResetPasswordAsync(user, token, newPassword);
        if (!reset.Succeeded)
        {
            await transaction.RollbackAsync(cancellationToken); // gives the link back
            var tokenProblem = reset.Errors.Any(e => e.Code == "InvalidToken");
            return tokenProblem ? invalid : new SetupResult(SetupOutcome.PasswordRejected, reset.Errors.ToList());
        }

        user.MustChangePassword = false;
        user.InitialPasswordExpiresAt = null; // a link replaces the default password for good
        await users.UpdateSecurityStampAsync(user); // every other session of the account falls
        await users.UpdateAsync(user);
        await transaction.CommitAsync(cancellationToken);

        // Two-factor settings are never touched by a link. No sign-in is opened either: the user signs in normally.
        await SafeAudit.RunAsync(logger, () => audit.JournaliserAsync(user, TypeActionAudit.PasswordResetCompleted,
            user.Email ?? string.Empty, "Mot de passe défini à l'aide d'un lien."));
        return new SetupResult(SetupOutcome.Succeeded, []);
    }

    /// <summary>SHA-256 of the token in lowercase hexadecimal: the token itself is never stored.</summary>
    internal static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
