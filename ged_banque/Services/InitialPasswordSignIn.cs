using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>What a sign-in with the default password ends with: no session, and a message for the sign-in page.</summary>
/// <param name="LinkSent">True when the link left (or one that left less than 15 minutes ago is still valid).</param>
public sealed record InitialPasswordDivert(bool LinkSent, string Message);

/// <summary>
/// The first user load gives every account the SAME default password (scripts/load-users.sql). Whoever knows it could open
/// a colleague's account that has not been activated yet. So, when e-mail is on (always, outside Development: see
/// StartupConfigurationValidator), the default password no longer opens a session: it sends the account's own mailbox the
/// password link that administrators already send, and only the owner of that mailbox can finish.
/// </summary>
public interface IInitialPasswordSignIn
{
    /// <summary>
    /// Called after the right password. Null: the sign-in goes on. Otherwise the password is still the default one, the sign-in
    /// stops there (the caller opens no session) and the result says what to show. Never throws for a failed sending: it is
    /// logged, audited and told to the person.
    /// </summary>
    Task<InitialPasswordDivert?> DivertToEmailedLinkAsync(ApplicationUser user, CancellationToken cancellationToken = default);
}

public sealed class InitialPasswordSignIn(
    IPasswordSetupLinkService links,
    ApplicationDbContext context,
    IAuditService audit,
    IOptions<EmailOptions> email,
    TimeProvider time,
    ILogger<InitialPasswordSignIn> logger) : IInitialPasswordSignIn
{
    /// <summary>A sign-in with the default password sends at most one link in this window: a guesser cannot flood the mailbox.</summary>
    public static readonly TimeSpan ResendAfter = TimeSpan.FromMinutes(15);

    public const string LinkSentMessage =
        "Première connexion : pour protéger votre compte, un lien pour choisir votre mot de passe vient d'être envoyé à votre adresse e-mail. Il est valable 24 heures.";

    public const string LinkNotSentMessage =
        "Première connexion : le lien pour choisir votre mot de passe n'a pas pu être envoyé. Réessayez dans quelques minutes ; si le problème continue, contactez l'administrateur.";

    public async Task<InitialPasswordDivert?> DivertToEmailedLinkAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        // E-mail off is only possible in Development: there, the default password keeps working as before.
        if (!email.Value.Active) return null;

        // The default password is the one in use until the person chooses theirs or redeems a link (both clear the date).
        if (user.InitialPasswordExpiresAt is null) return null;

        if (!await EmailedLinkRecentlySentAsync(user, cancellationToken))
        {
            try
            {
                await links.SendByEmailAsync(user, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The password link of a sign-in with the default password could not be sent.");
                // Whatever the failed sending left pending (a mail row in the Added state) must not ride along with the audit's save.
                context.ChangeTracker.Clear();
                await Audit(user, "Mot de passe par défaut : pas de session ; l'envoi du lien de définition a échoué.");
                return new InitialPasswordDivert(false, LinkNotSentMessage);
            }
        }

        await Audit(user, "Mot de passe par défaut : pas de session, lien de définition envoyé à l'adresse du compte.");
        return new InitialPasswordDivert(true, LinkSentMessage);
    }

    /// <summary>
    /// The current link was issued less than <see cref="ResendAfter"/> ago, is still valid and unused, AND its e-mail is in the
    /// queue. A link shown on a screen (break-glass), or one whose e-mail could not be queued or failed, does not count: the
    /// person would be told a mail left when none did.
    /// </summary>
    private async Task<bool> EmailedLinkRecentlySentAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        var now = time.GetLocalNow().DateTime;
        if (user.SetupLinkIssuedAt is not { } issued || issued <= now - ResendAfter) return false;
        if (user.SetupLinkExpiresAt is not { } expires || expires <= now || user.SetupLinkUsedAt is not null) return false;
        if (string.IsNullOrWhiteSpace(user.Email)) return false;

        var recipient = user.Email;
        return await context.CourrielsSortants.AnyAsync(
            c => c.Destinataire == recipient && c.CorpsExpireLe == expires && c.Statut != StatutCourriel.Echec, cancellationToken);
    }

    private Task Audit(ApplicationUser user, string details) =>
        SafeAudit.RunAsync(logger, () => audit.JournaliserAsync(user, TypeActionAudit.ConnexionEchouee, user.Email ?? string.Empty,
            details, ResultatAudit.Echec));
}
