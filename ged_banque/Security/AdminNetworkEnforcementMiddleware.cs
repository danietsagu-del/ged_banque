using System.Collections.Concurrent;
using System.Security.Claims;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Security;

/// <summary>
/// Q11, on every request: an administrator session is only valid from the allowed networks, not only at sign-in. A request of
/// an administrator session from elsewhere (a stolen cookie) closes every session of the account (new security stamp), is
/// audited, and goes back to the sign-in page. At most one audit row per account and minute, so a replayed cookie cannot fill
/// the audit table while the stamp change reaches it (the stamp is checked every <see cref="SessionPolicy.StampValidationInterval"/>).
/// </summary>
public sealed class AdminNetworkEnforcementMiddleware(RequestDelegate next, TimeProvider time)
{
    private static readonly TimeSpan AuditEvery = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastAudit = new();

    public async Task InvokeAsync(HttpContext context, IAdminNetworkPolicy networks)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true
            || !user.IsInRole(RoleNames.AdministrateurIT)
            || networks.IsAllowed(context.Connection.RemoteIpAddress))
        {
            await next(context);
            return;
        }

        var services = context.RequestServices;
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var account = await users.GetUserAsync(user);
        if (account != null)
        {
            var logger = services.GetRequiredService<ILogger<AdminNetworkEnforcementMiddleware>>();
            var stamp = await users.UpdateSecurityStampAsync(account); // every session of the account falls, this cookie included
            // A concurrency failure means a parallel request of the same cookie renewed the stamp first: the sessions are closed.
            bool sessionsClosed = stamp.Succeeded
                || (stamp.Errors.Any() && stamp.Errors.All(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)));
            if (!sessionsClosed)
                logger.LogError("The security stamp of an administrator used from outside the allowed networks was not renewed: {Errors}",
                    string.Join("; ", stamp.Errors.Select(e => e.Code)));

            var now = time.GetUtcNow();
            var id = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? account.Id;
            if (TryReserveAudit(id, now, out var previous))
            {
                var sessions = sessionsClosed
                    ? "Toutes les sessions du compte sont fermées."
                    : "Cette session est fermée ; la fermeture des autres sessions du compte a échoué.";
                try
                {
                    await services.GetRequiredService<IAuditService>().JournaliserAsync(account, TypeActionAudit.ConnexionEchouee, account.Email ?? string.Empty,
                        $"Session administrateur refusée : réseau non autorisé ({ClientAddress.Normalize(context.Connection.RemoteIpAddress)}). {sessions}",
                        ResultatAudit.Echec);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "An audit write failed; the audited operation continues.");
                    ReleaseAudit(id, now, previous); // only a written row silences the next ones of the minute
                }
            }
        }

        await services.GetRequiredService<SignInManager<ApplicationUser>>().SignOutAsync();

        if (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
            context.Response.Redirect("/Account/Login");
        else
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
    }

    /// <summary>
    /// Takes the account's audit slot of the minute atomically, before the write: of a burst of parallel requests, one only
    /// writes. <paramref name="previous"/> is what to put back if the write fails.
    /// </summary>
    private bool TryReserveAudit(string id, DateTimeOffset now, out DateTimeOffset? previous)
    {
        if (!_lastAudit.TryGetValue(id, out var last))
        {
            previous = null;
            return _lastAudit.TryAdd(id, now);
        }
        previous = last;
        return now - last >= AuditEvery && _lastAudit.TryUpdate(id, now, last);
    }

    private void ReleaseAudit(string id, DateTimeOffset reserved, DateTimeOffset? previous)
    {
        if (previous is { } before) _lastAudit.TryUpdate(id, before, reserved);
        else _lastAudit.TryRemove(new KeyValuePair<string, DateTimeOffset>(id, reserved));
    }
}
