using System.Text;
using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>
/// Announces a published version by e-mail to the people the publisher chooses: the publisher types the addresses and the
/// text, and the messages are queued in ONE unit of work with the announcement row. The message only invites the reader to sign
/// in to the application (the access policy still decides who may open the document). The unique index on the version
/// makes a second send impossible. The same mechanism serves every document type.
/// </summary>
public interface IPublicationAnnouncementService
{
    /// <summary>Null when the document does not exist. <see cref="AnnouncementDraft.Refusal"/> says why it cannot be notified.</summary>
    Task<AnnouncementDraft?> DraftAsync(Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>The same for a document the caller has already loaded (with its type, direction and versions): no second read of it.</summary>
    Task<AnnouncementDraft> DraftAsync(Document document, CancellationToken cancellationToken = default);

    /// <summary><paramref name="recipients"/> is the text typed by the publisher: addresses separated by line breaks, commas, semicolons or spaces.</summary>
    Task<AnnouncementOutcome> SendAsync(Guid documentId, string subject, string body, string? recipients,
        Employe author, CancellationToken cancellationToken = default);
}

public sealed record AnnouncementDraft(
    Guid DocumentId, Guid? VersionId, int VersionNumber, string Reference, string Title, string TypeName,
    string Subject, string Body, PublicationAnnouncement? Existing, string? Refusal);

public enum AnnouncementOutcomeKind { Sent, AlreadyAnnounced, NotAnnounceable, Invalid }

/// <param name="WithoutAccessCount">Addresses that match no active account allowed to see the document: they get the message but cannot open it.</param>
/// <param name="ExternalCount">Addresses outside the domains of the bank (traced in the audit).</param>
public sealed record AnnouncementOutcome(AnnouncementOutcomeKind Kind, int RecipientCount = 0, string? Message = null,
    int WithoutAccessCount = 0, int ExternalCount = 0);

/// <summary>The addresses found in the text typed by the publisher: lower-cased, de-duplicated, valid ones apart from the others.</summary>
public sealed record ParsedRecipients(IReadOnlyList<string> Valid, IReadOnlyList<string> Invalid);

public sealed class PublicationAnnouncementService(
    ApplicationDbContext db, IDocumentAccessPolicy access, IFileCourriels mailQueue, IPublicLinkBuilder links,
    IOptions<AccountOptions> account, IOptions<AnnouncementOptions> limits,
    TimeProvider time, ILogger<PublicationAnnouncementService> logger) : IPublicationAnnouncementService
{
    public const int SubjectMaxLength = 200;
    public const int BodyMaxLength = 5000;

    /// <summary>One batch of the e-mail sender: this page is not a mailing tool.</summary>
    public const int MaxRecipients = 50;

    public async Task<AnnouncementDraft?> DraftAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var document = await db.Documents.AsNoTracking()
            .Include(d => d.TypeDocument).Include(d => d.Direction).Include(d => d.Versions)
            .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);
        return document is null ? null : await DraftAsync(document, cancellationToken);
    }

    public async Task<AnnouncementDraft> DraftAsync(Document document, CancellationToken cancellationToken = default)
    {
        var active = document.Versions.FirstOrDefault(v => v.EstActive);
        var existing = active is null ? null : await db.PublicationAnnouncements.AsNoTracking()
            .Include(a => a.SentByEmploye)
            .FirstOrDefaultAsync(a => a.VersionDocumentId == active.Id, cancellationToken);

        string? refusal = !document.EstActif ? "Ce document n'est plus actif : il ne peut pas être notifié."
            : document.EstBloque ? "Ce document est bloqué : il ne peut pas être notifié."
            : document.Statut == StatutDocument.Archive ? "Ce document est archivé : il ne peut pas être notifié."
            : active is null ? "Ce document n'a pas de version en vigueur."
            : null;

        int number = active?.NumeroVersion ?? 0;
        string kind = number > 1 ? "Nouvelle version" : "Nouvelle publication";
        string subject = Clean($"[GED] {kind} : {document.Reference} - {document.Titre}", SubjectMaxLength, singleLine: true);
        string body = DefaultBody(document, number);

        return new AnnouncementDraft(document.Id, active?.Id, number, document.Reference, document.Titre, document.TypeDocument.Nom,
            subject, body, existing, refusal);
    }

    /// <summary>Splits the typed text on line breaks, commas, semicolons and spaces; an address is kept only when it is a plain address.</summary>
    public static ParsedRecipients ParseRecipients(string? text)
    {
        var valid = new List<string>();
        var invalid = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in (text ?? string.Empty).Split(['\r', '\n', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!IsPlainAddress(token)) invalid.Add(token);
            else if (seen.Add(token)) valid.Add(token.ToLowerInvariant());
        }

        return new ParsedRecipients(valid, invalid);
    }

    // A bare "name@domain.tld": no display name, no quoting, no angle brackets (MailAddress alone would accept them).
    private static bool IsPlainAddress(string token) =>
        token.Length <= 254 && token.IndexOfAny(['"', '<', '>', '(', ')', '[', ']', '\\']) < 0
        && System.Net.Mail.MailAddress.TryCreate(token, out var address)
        && string.Equals(address.Address, token, StringComparison.OrdinalIgnoreCase)
        && address.Host.Contains('.') && !address.Host.StartsWith('.') && !address.Host.EndsWith('.');

    public async Task<AnnouncementOutcome> SendAsync(Guid documentId, string subject, string body, string? recipients,
        Employe author, CancellationToken cancellationToken = default)
    {
        subject = Clean(subject, SubjectMaxLength, singleLine: true);
        body = Clean(body, BodyMaxLength, singleLine: false);
        if (subject.Length == 0 || body.Length == 0)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message: "L'objet et le message sont obligatoires.");
        string? applicationBase = ApplicationBase();
        if ((AnnouncementRules.FindForeignLink(subject, applicationBase) ?? AnnouncementRules.FindForeignLink(body, applicationBase)) is { } link)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message: AnnouncementRules.LinkRefusal(link));

        var parsed = ParseRecipients(recipients);
        if (parsed.Invalid.Count > 0)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message: "Adresse(s) e-mail invalide(s) : "
                + string.Join(", ", parsed.Invalid.Take(5)) + (parsed.Invalid.Count > 5 ? $" et {parsed.Invalid.Count - 5} autre(s)." : "."));
        if (parsed.Valid.Count == 0)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message: "Indiquez au moins une adresse e-mail.");
        if (parsed.Valid.Count > MaxRecipients)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message: $"{MaxRecipients} destinataires au maximum par annonce.");

        var configured = account.Value.AllowedEmailDomains;
        var outside = parsed.Valid.Where(address => AnnouncementRules.IsOutsideTheBank(address, configured)).ToList();
        if (outside.Count > 0 && !limits.Value.AllowExternalRecipients)
        {
            var bankDomains = AnnouncementRules.BankDomains(configured);
            return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message: "Adresse(s) hors des domaines de la banque : "
                + string.Join(", ", outside.Take(5)) + (outside.Count > 5 ? $" et {outside.Count - 5} autre(s)" : "")
                + (bankDomains.Count > 0
                    ? $". Les notifications ne partent qu'aux adresses {string.Join(", ", bankDomains.Select(d => "@" + d))}."
                    : ". Aucun domaine de la banque n'est configuré (Account:AllowedEmailDomains) : contactez l'administrateur."));
        }

        var draft = await DraftAsync(documentId, cancellationToken);
        if (draft is null || draft.Refusal is not null || draft.VersionId is null)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.NotAnnounceable, Message: draft?.Refusal ?? "Document introuvable.");
        if (draft.Existing is not null)
            return new AnnouncementOutcome(AnnouncementOutcomeKind.AlreadyAnnounced, draft.Existing.RecipientCount);

        // Only the typed addresses are looked up (never every reader of the document).
        var readers = (await access.UsersWhoMaySeeAsync(documentId, parsed.Valid, cancellationToken))
            .Select(r => r.Email).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int withoutAccess = parsed.Valid.Count(address => !readers.Contains(address));

        // The reader always learns who wrote the text: the server signs it, the author cannot change or remove the signature.
        string? directionName = await db.Directions.AsNoTracking().Where(d => d.Id == author.DirectionId).Select(d => d.Nom)
            .FirstOrDefaultAsync(cancellationToken);
        string sentBody = AnnouncementRules.SentBody(body, author, directionName);

        // The daily ceiling of the author is read and used under a lock of that author: two sends at the same time cannot both
        // pass it. The announcement and its messages are written together, or not at all.
        return await AmbientTransaction.RunAsync(db, async () =>
        {
            await SqlAppLock.AcquireAsync(db, $"announcement-ceiling:{author.Id}", cancellationToken: cancellationToken);
            var dayStart = time.GetLocalNow().Date;
            int alreadyToday = await db.PublicationAnnouncements
                .Where(a => a.SentByEmployeId == author.Id && a.SentAt >= dayStart)
                .SumAsync(a => (int?)a.RecipientCount, cancellationToken) ?? 0;
            int ceiling = limits.Value.MaxRecipientsPerDay;
            if (alreadyToday + parsed.Valid.Count > ceiling)
                return new AnnouncementOutcome(AnnouncementOutcomeKind.Invalid, Message:
                    $"Plafond quotidien atteint : {alreadyToday} destinataire(s) déjà notifié(s) aujourd'hui sur {ceiling} autorisés. Réessayez demain.");

            var announcement = new PublicationAnnouncement
            {
                DocumentId = documentId, VersionDocumentId = draft.VersionId.Value, SentByEmployeId = author.Id,
                SentAt = time.GetLocalNow().DateTime, Subject = subject, Body = body, RecipientCount = parsed.Valid.Count, Recipients = string.Join(";", parsed.Valid)
            };

            db.PublicationAnnouncements.Add(announcement);
            var staged = mailQueue.Stage(parsed.Valid, subject, sentBody, announcement.Id);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                // Another publisher (or a second click) announced this version first.
                foreach (var message in staged) db.Entry(message).State = EntityState.Detached;
                db.Entry(announcement).State = EntityState.Detached;
                logger.LogInformation("Version {VersionId} was already announced.", draft.VersionId);
                return new AnnouncementOutcome(AnnouncementOutcomeKind.AlreadyAnnounced);
            }

            return new AnnouncementOutcome(AnnouncementOutcomeKind.Sent, parsed.Valid.Count, WithoutAccessCount: withoutAccess, ExternalCount: outside.Count);
        }, cancellationToken: cancellationToken);
    }

    // The public address of the application, the only link a text may hold; null when none is configured.
    private string? ApplicationBase()
    {
        try { return links.Build("/"); }
        catch (InvalidOperationException) { return null; }
    }

    private string DefaultBody(Document document, int versionNumber)
    {
        var text = new StringBuilder();
        text.AppendLine("Bonjour,");
        text.AppendLine();
        text.AppendLine(versionNumber > 1
            ? "Une nouvelle version d'un document est disponible dans la GED :"
            : "Un nouveau document est disponible dans la GED :");
        text.AppendLine();
        text.AppendLine($"Type : {document.TypeDocument.Nom}");
        text.AppendLine($"Référence : {document.Reference}{(versionNumber > 1 ? $" (version {versionNumber})" : "")}");
        text.AppendLine($"Titre : {document.Titre}");
        text.AppendLine($"Direction : {document.Direction.Nom}");
        text.AppendLine($"Date : {time.GetLocalNow().DateTime:dd/MM/yyyy}");

        // A link to the application only when it can work for the reader: not without a public address, and not a
        // loopback address (localhost, a developer machine), which no recipient could open.
        string? link = null;
        try { link = links.Build($"/Documents/Details/{document.Id}"); }
        catch (InvalidOperationException) { /* no public address configured: the message goes without a link */ }
        if (LinkCanBeOpenedByRecipients(link))
        {
            text.AppendLine();
            text.AppendLine($"Consulter le document : {link}");
        }

        text.AppendLine();
        text.Append("Pour le consulter, connectez-vous à la GED avec votre compte.");
        return text.ToString();
    }

    /// <summary>True for an absolute link that is not a loopback address (localhost, 127.0.0.1, ::1): only such a link can work for a recipient.</summary>
    internal static bool LinkCanBeOpenedByRecipients(string? link) =>
        link is not null && Uri.TryCreate(link, UriKind.Absolute, out var uri) && !uri.IsLoopback;

    /// <summary>Trims, normalises line breaks, removes control characters (and every line break in a subject) and caps the length.</summary>
    internal static string Clean(string? value, int maxLength, bool singleLine)
    {
        var text = (value ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        var cleaned = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c == '\n') cleaned.Append(singleLine ? ' ' : '\n');
            else if (c == '\t') cleaned.Append(' ');
            else if (!char.IsControl(c)) cleaned.Append(c);
        }

        var result = cleaned.ToString().Trim();
        if (singleLine) result = string.Join(' ', result.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return result.Length > maxLength ? result[..maxLength].TrimEnd() : result;
    }
}
