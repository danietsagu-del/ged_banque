using ged_banque.Services;
using ged_banque.Options;
using Microsoft.Extensions.Options;
using ged_banque.Data;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Cli;

/// <summary>
/// <c>--requeue-failed-emails [--since yyyy-MM-dd] [--dry-run]</c>: puts back in the queue the e-mails of notifications that failed for
/// good (a relay down for longer than the retry window, for example). Only the e-mails of a NOTIFICATION of a publication can come
/// back: their text is kept with the notification, whereas the body of any other failed message was emptied. A message whose
/// document was blocked, archived or deactivated since is not put back, nor one that breaks today's rules of an announcement (a link in
/// its text, an address outside the bank while they are not allowed): a message queued before those rules stays where it is. A message
/// put back is signed again by its author. Default period: the last 7 days.
/// </summary>
public static class RequeueFailedEmailsCommand
{
    public const string Name = "--requeue-failed-emails";
    public const string SinceFlag = "--since";
    public const string DryRunFlag = "--dry-run";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        bool dryRun = args.Contains(DryRunFlag, StringComparer.Ordinal);
        var time = services.GetRequiredService<TimeProvider>();
        var now = time.GetLocalNow().DateTime;

        DateTime since = now.AddDays(-7);
        int at = Array.IndexOf(args, SinceFlag);
        if (at >= 0)
        {
            if (at + 1 >= args.Length || !DateTime.TryParseExact(args[at + 1], "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out since))
            {
                await output.WriteLineAsync($"Usage : {Name} [{SinceFlag} aaaa-mm-jj] [{DryRunFlag}]");
                return AdminExitCode.Usage;
            }
        }

        var db = services.GetRequiredService<ApplicationDbContext>();
        var failed = await db.CourrielsSortants
            .Include(c => c.PublicationAnnouncement).ThenInclude(a => a!.Document)
            .Include(c => c.PublicationAnnouncement).ThenInclude(a => a!.SentByEmploye).ThenInclude(e => e.Direction)
            .Where(c => c.Statut == StatutCourriel.Echec && c.DateCreation >= since)
            .ToListAsync();

        var configuredDomains = services.GetRequiredService<IOptions<AccountOptions>>().Value.AllowedEmailDomains;
        bool externalAllowed = services.GetRequiredService<IOptions<AnnouncementOptions>>().Value.AllowExternalRecipients;
        string? applicationBase = null;
        try { applicationBase = services.GetRequiredService<IPublicLinkBuilder>().Build("/"); }
        catch (InvalidOperationException) { /* no public address: every link is foreign */ }

        int requeued = 0, documentNoLongerAnnounceable = 0, withoutText = 0, againstTheRules = 0;
        foreach (var email in failed)
        {
            var announcement = email.PublicationAnnouncement;
            if (announcement is null) { withoutText++; continue; } // its body was emptied: nothing to send again

            var document = announcement.Document;
            if (!document.EstActif || document.EstBloque || document.Statut == StatutDocument.Archive) { documentNoLongerAnnounceable++; continue; }
            if ((AnnouncementRules.FindForeignLink(announcement.Subject, applicationBase) ?? AnnouncementRules.FindForeignLink(announcement.Body, applicationBase)) is not null
                || (!externalAllowed && AnnouncementRules.IsOutsideTheBank(email.Destinataire, configuredDomains)))
            {
                againstTheRules++;
                continue;
            }

            requeued++;
            if (dryRun) continue;

            // The text of the notification, kept with it, signed again by its author (as when it was first queued).
            var author = announcement.SentByEmploye;
            email.Corps = AnnouncementRules.SentBody(announcement.Body, author, author.Direction?.Nom);
            email.Statut = StatutCourriel.EnAttente;
            email.NombreTentatives = 0;
            email.DerniereErreur = null;
            email.ReservedAt = null;
            email.DateProchaineTentative = now;
        }

        if (!dryRun) await db.SaveChangesAsync();

        await output.WriteLineAsync($"{(dryRun ? "(simulation) " : string.Empty)}{requeued} e-mail(s) remis en file depuis le {since:dd/MM/yyyy}.");
        if (documentNoLongerAnnounceable > 0)
            await output.WriteLineAsync($"{documentNoLongerAnnounceable} e-mail(s) laissé(s) en échec : leur document est bloqué, archivé ou inactif.");
        if (againstTheRules > 0)
            await output.WriteLineAsync($"{againstTheRules} e-mail(s) laissé(s) en échec : leur texte contient un lien ou leur destinataire est hors des domaines de la banque.");
        if (withoutText > 0)
            await output.WriteLineAsync($"{withoutText} e-mail(s) en échec ne sont pas ceux d'une notification : leur contenu a été vidé, ils ne peuvent pas être remis en file.");
        return AdminExitCode.Success;
    }
}
