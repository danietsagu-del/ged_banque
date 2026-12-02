using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>
/// The ONLY place where the status of an access request changes. Allowed: EnAttente -> Acceptee | Refusee, and
/// Acceptee -> Revoquee. Anything else is a bug and throws.
/// </summary>
public interface IAccessRequestLifecycle
{
    /// <summary>EnAttente -> Acceptee or Refusee (the extraction of the copy stays with the caller).</summary>
    Task DecideAsync(Guid requestId, StatutDemandeAcces decision, Guid? actorEmployeId, string? reason, CancellationToken cancellationToken = default);

    /// <summary>Acceptee -> Revoquee, and the temporary copy is purged (idempotent). The requester is notified if still active.</summary>
    Task RevokeAndPurgeAsync(Guid requestId, string? reason, Guid? actorEmployeId, CancellationToken cancellationToken = default);

    /// <summary>Closes every open request of a user: pending -> Refusee, accepted -> Revoquee + purge. Returns how many.</summary>
    Task<int> CloseForUserAsync(string userId, string reason, CancellationToken cancellationToken = default);

    /// <summary>Same, for every open request on a document (blocked, deleted, restricted...).</summary>
    Task<int> CloseForDocumentAsync(Guid documentId, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every accepted request whose access period (24 h by default) is over becomes Revoquee: the copy is purged, the requester is told,
    /// and the audit keeps one line per request. The manual "Révoquer" button stays for an earlier end. Returns how many.
    /// </summary>
    Task<int> RevokeExpiredAsync(CancellationToken cancellationToken = default);
}

public sealed class AccessRequestLifecycle(
    ApplicationDbContext context,
    IRecuperationArchiveService retrieval,
    INotificationService notifications,
    IAuditService audit,
    TimeProvider time,
    ILogger<AccessRequestLifecycle> logger) : IAccessRequestLifecycle
{
    private const string SystemActor = "Système";

    /// <summary>The single gate: refuses every transition that is not in the table above.</summary>
    internal static void EnsureAllowed(StatutDemandeAcces from, StatutDemandeAcces to)
    {
        bool allowed = (from == StatutDemandeAcces.EnAttente && to is StatutDemandeAcces.Acceptee or StatutDemandeAcces.Refusee)
                       || (from == StatutDemandeAcces.Acceptee && to == StatutDemandeAcces.Revoquee);
        if (!allowed)
            throw new InvalidOperationException($"Access request transition {from} -> {to} is not allowed.");
    }

    private void Apply(DemandeAccesDocument request, StatutDemandeAcces to, Guid? actor, string? reason)
    {
        EnsureAllowed(request.Statut, to);
        request.Statut = to;
        request.DateTraitement = time.GetLocalNow().DateTime;
        request.TraiteParId = actor;
        request.MotifDecision = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        request.NotificationLue = false;
    }

    public async Task DecideAsync(Guid requestId, StatutDemandeAcces decision, Guid? actorEmployeId, string? reason, CancellationToken cancellationToken = default)
    {
        var request = await context.DemandesAcces.FirstAsync(d => d.Id == requestId, cancellationToken);
        Apply(request, decision, actorEmployeId, reason);
        if (decision == StatutDemandeAcces.Acceptee)
        {
            // The availability window starts at the ACCEPTANCE (never at a later extraction or retry).
            request.DateMiseADisposition = request.DateTraitement;
            request.DateExpirationAcces = request.DateTraitement + retrieval.DureeAcces;
        }
        await context.SaveChangesAsync(cancellationToken);
        await MarkHandledAsync(request.Id, cancellationToken);
    }

    public async Task RevokeAndPurgeAsync(Guid requestId, string? reason, Guid? actorEmployeId, CancellationToken cancellationToken = default)
    {
        var request = await context.DemandesAcces.FirstAsync(d => d.Id == requestId, cancellationToken);
        Apply(request, StatutDemandeAcces.Revoquee, actorEmployeId, reason);
        await context.SaveChangesAsync(cancellationToken);

        await retrieval.SupprimerCopieTemporaireAsync(request, cancellationToken);
        await NotifyAsync(request.Id, cancellationToken);
    }

    public async Task<int> CloseForUserAsync(string userId, string reason, CancellationToken cancellationToken = default)
    {
        var ids = await context.DemandesAcces
            .Where(d => d.Demandeur.UtilisateurId == userId && (d.Statut == StatutDemandeAcces.EnAttente || d.Statut == StatutDemandeAcces.Acceptee))
            .Select(d => d.Id).ToListAsync(cancellationToken);
        return await CloseAsync(ids, reason, "l'utilisateur", cancellationToken);
    }

    public async Task<int> RevokeExpiredAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetLocalNow().DateTime;
        var ids = await context.DemandesAcces
            .Where(d => d.Statut == StatutDemandeAcces.Acceptee && d.DateExpirationAcces != null && d.DateExpirationAcces <= now)
            .Select(d => d.Id).ToListAsync(cancellationToken);
        return await CloseAsync(ids, "Durée d'accès écoulée : révocation automatique.", "l'expiration", cancellationToken, expiry: true);
    }

    public async Task<int> CloseForDocumentAsync(Guid documentId, string reason, CancellationToken cancellationToken = default)
    {
        var ids = await context.DemandesAcces
            .Where(d => d.DocumentId == documentId && (d.Statut == StatutDemandeAcces.EnAttente || d.Statut == StatutDemandeAcces.Acceptee))
            .Select(d => d.Id).ToListAsync(cancellationToken);
        return await CloseAsync(ids, reason, "le document", cancellationToken);
    }

    private async Task<int> CloseAsync(List<Guid> ids, string reason, string scope, CancellationToken cancellationToken, bool expiry = false)
    {
        foreach (var id in ids)
        {
            var request = await context.DemandesAcces.Include(d => d.Document).FirstAsync(d => d.Id == id, cancellationToken);
            bool wasAccepted = request.Statut == StatutDemandeAcces.Acceptee;
            Apply(request, wasAccepted ? StatutDemandeAcces.Revoquee : StatutDemandeAcces.Refusee, null, reason);
            await context.SaveChangesAsync(cancellationToken);
            await MarkHandledAsync(request.Id, cancellationToken);

            if (wasAccepted) await retrieval.SupprimerCopieTemporaireAsync(request, cancellationToken);

            await audit.JournaliserTentativeAsync(SystemActor, TypeActionAudit.RequestAutoClosed,
                $"Demande n° {request.Numero} ({request.Document.Reference}) clôturée automatiquement : {reason}");
            await NotifyAsync(request.Id, cancellationToken, expiry);
        }

        if (ids.Count > 0) logger.LogInformation("{Count} access request(s) closed for {Scope}.", ids.Count, scope);
        return ids.Count;
    }

    // The request no longer waits: the "new request" notification of each administrator is read (the bell counts what is left to do).
    private async Task MarkHandledAsync(Guid requestId, CancellationToken cancellationToken)
    {
        try { await notifications.MarkRequestHandledAsync(requestId, cancellationToken); }
        catch (Exception ex) { logger.LogError(ex, "The notifications of access request {Id} could not be marked as read.", requestId); }
    }

    // A notification must never undo a decision already saved; NotificationService itself skips disabled accounts.
    private async Task NotifyAsync(Guid requestId, CancellationToken cancellationToken, bool expiry = false)
    {
        try
        {
            // An expiry is told in the application only; any other closing keeps its e-mail.
            if (expiry) await notifications.NotifierExpirationAsync(requestId, cancellationToken);
            else await notifications.NotifierDecisionAsync(requestId, cancellationToken);
        }
        catch (Exception ex) { logger.LogError(ex, "Notification failed for access request {Id}.", requestId); }
    }
}
