using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Services;
using Microsoft.Extensions.Options;

namespace ged_banque.Security;

/// <summary>
/// The alarm raised when the administrator limiter reaches its threshold on an account: an anomaly row for the supervision
/// screen and a mail to the security mailbox. Never throws: the refusal the caller gives must not depend on the alarm.
/// (AccountController keeps its own private copy of the same alarm for sign-in, password change and second-factor codes;
/// it moves here when that controller is split.)
/// </summary>
public interface IAdminAlarm
{
    /// <param name="what">What was being tried, in French, for the texts ("mots de passe", "renouvellement des codes"...).</param>
    Task RaiseAsync(ApplicationUser administrator, string client, string what);
}

public sealed class AdminAlarm(
    ApplicationDbContext context,
    IFileCourriels mailQueue,
    IOptions<SecurityOptions> security,
    TimeProvider time,
    ILogger<AdminAlarm> logger) : IAdminAlarm
{
    public Task RaiseAsync(ApplicationUser administrator, string client, string what) =>
        SafeAudit.RunAsync(logger, async () =>
        {
            context.AnomaliesLog.Add(new AnomalieLog
            {
                TypeAnomalie = TypeAnomalie.AccesNonAutorise,
                Description = $"Échecs répétés ({what}) sur le compte administrateur « {administrator.Email} » depuis l'adresse {client} : cette adresse est bloquée 15 minutes pour ce compte, ou le compte lui-même une heure.",
                DateHeure = time.GetLocalNow().DateTime,
                EstResolue = false
            });
            await context.SaveChangesAsync();

            if (!string.IsNullOrWhiteSpace(security.Value.AlertEmail))
                await mailQueue.EnfilerAsync(security.Value.AlertEmail, "[GED] ALERTE : échecs répétés sur un compte administrateur",
                    $"Plusieurs échecs ({what}) ont visé le compte administrateur « {administrator.Email} » depuis l'adresse {client}. " +
                    "Cette adresse est bloquée 15 minutes pour ce compte (ou le compte lui-même une heure, s'il est visé depuis plusieurs adresses).");
        });
}
