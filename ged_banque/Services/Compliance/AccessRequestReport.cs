using ged_banque.Data;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services.Compliance;

/// <summary>A request still pending after more than <see cref="AccessRequestReport.StaleAfter"/>.</summary>
public sealed record StaleRequest(int Number, string DocumentReference, string Requester, string RequesterDirection, string DocumentDirection,
    DateTime RequestedAt, int AgeDays);

/// <summary>
/// « Demandes d'accès »: the requests of the period by status and how fast they were treated, and (whatever the period: it is a
/// backlog) the pending ones that wait too long.
/// </summary>
public sealed record AccessRequestResult(
    ReportPeriod Period, int Pending, int Accepted, int Refused, int AutoClosed, int Revoked,
    double? MedianHours, double? MaxHours, IReadOnlyList<StaleRequest> Stale) : IComplianceReport
{
    public ComplianceReportKind Kind => ComplianceReportKind.Access;
    public string Caption => "Demandes encore en attente depuis plus de 5 jours, quelle que soit la période.";
    public string? Note => "Les chiffres portent sur les demandes déposées pendant la période ; le délai de traitement, sur celles acceptées ou refusées par une personne (hors fermetures automatiques).";
    public string EmptyMessage => "Aucune demande n'attend depuis plus de 5 jours.";

    public int Total => Pending + Accepted + Refused + AutoClosed + Revoked;

    public IReadOnlyList<ReportFigure> Figures =>
    [
        new("Demandes déposées sur la période", ReportText.Number(Total)),
        new("En attente", ReportText.Number(Pending)),
        new("Acceptées", ReportText.Number(Accepted)),
        new("Refusées", ReportText.Number(Refused)),
        new("Fermées automatiquement (compte désactivé ou document bloqué)", ReportText.Number(AutoClosed)),
        new("Révoquées", ReportText.Number(Revoked)),
        new("Délai de traitement médian (heures)", MedianHours is { } median ? ReportText.Decimal((decimal)median) : "Aucune demande traitée"),
        new("Délai de traitement maximal (heures)", MaxHours is { } max ? ReportText.Decimal((decimal)max) : "Aucune demande traitée")
    ];

    public ReportTable Table => new(
        ["Numéro", "Document", "Demandeur", "Direction du demandeur", "Direction du document", "Déposée le", "Âge (jours)"],
        Stale.Select(s => (IReadOnlyList<string>)
            ["Demande_" + ReportText.Number(s.Number), s.DocumentReference, s.Requester, s.RequesterDirection, s.DocumentDirection, ReportText.Date(s.RequestedAt),
             ReportText.Number(s.AgeDays)]).ToList());
}

public interface IAccessRequestReport
{
    Task<AccessRequestResult> BuildAsync(AccessSubject subject, ReportPeriod period, CancellationToken cancellationToken = default);
}

/// <summary>
/// The requests are read through the access policy (<see cref="IDocumentAccessPolicy.FilterVisible"/>: the documents the subject
/// may see). Requester names only, never an e-mail address. A revoked request keeps no decision date of its own (the revocation
/// overwrites it), so the treatment time is measured on the accepted and refused ones. A request the SYSTEM closed (an account
/// deactivated, a document blocked) is a refusal with a <c>RequestAutoClosed</c> audit line: it is counted apart and never counts as
/// a treatment time. <c>TraiteParId</c> says nothing about it (an administrator without an Employe decides with it null).
/// </summary>
public sealed class AccessRequestReport(ApplicationDbContext db, IDocumentAccessPolicy access, TimeProvider time) : IAccessRequestReport
{
    /// <summary>
    /// What <c>AccessRequestLifecycle</c> writes at the start of the details of the RequestAutoClosed audit line of a request
    /// ("Demande n° 12 (REF) clôturée automatiquement : ..."): the request is identified by this exact prefix, the " (" ends its number.
    /// </summary>
    public const string AutoClosedDetailsPrefix = "Demande n° ";

    /// <summary>A pending request is listed once it has waited MORE than this.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(5);

    /// <summary>Hours to treat a request; the median of an even count is the mean of the two middle values. Null when none.</summary>
    public static double? Median(IReadOnlyCollection<double> hours)
    {
        if (hours.Count == 0) return null;
        var sorted = hours.Order().ToList();
        int middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>True when a pending request filed at <paramref name="requestedAt"/> has waited more than <see cref="StaleAfter"/>.</summary>
    public static bool IsStale(DateTime requestedAt, DateTime now) => requestedAt < now - StaleAfter;

    public async Task<AccessRequestResult> BuildAsync(AccessSubject subject, ReportPeriod period, CancellationToken cancellationToken = default)
    {
        if (!subject.MayAccessDocuments) return new AccessRequestResult(period, 0, 0, 0, 0, 0, null, null, []);

        var visible = access.FilterVisible(subject, db.Documents.AsNoTracking()).Select(d => d.Id);
        var start = period.Start;
        var end = period.EndExclusive;
        var rows = await db.DemandesAcces.AsNoTracking()
            .Where(r => r.DateDemande >= start && r.DateDemande < end && visible.Contains(r.DocumentId))
            .Select(r => new
            {
                r.Numero, r.Statut, r.DateDemande, r.DateTraitement, DocumentReference = r.Document.Reference,
                AutoClosed = r.Statut == StatutDemandeAcces.Refusee
                             // A closure is written after its request, itself inside the period: the date bound keeps the
                             // look-up on the DateHeure index instead of a scan of the whole audit log per refused request.
                             && db.AuditLogs.Any(a => a.TypeAction == TypeActionAudit.RequestAutoClosed && a.DateHeure >= start
                                                      && a.Details.StartsWith(AutoClosedDetailsPrefix + r.Numero.ToString() + " (")),
                r.Demandeur.Prenom, r.Demandeur.Nom
            })
            .ToListAsync(cancellationToken);

        var now = time.GetLocalNow().DateTime;
        var treated = rows
            .Where(r => r.Statut is StatutDemandeAcces.Acceptee or StatutDemandeAcces.Refusee && !r.AutoClosed && r.DateTraitement != null)
            .Select(r => (r.DateTraitement!.Value - r.DateDemande).TotalHours)
            .ToList();

        // The backlog ignores the period: every request still pending that has waited more than StaleAfter, oldest first.
        var cutoff = now - StaleAfter;
        var staleRows = await db.DemandesAcces.AsNoTracking()
            .Where(r => r.Statut == StatutDemandeAcces.EnAttente && r.DateDemande < cutoff && visible.Contains(r.DocumentId))
            .OrderBy(r => r.DateDemande).ThenBy(r => r.Numero)
            .Select(r => new
            {
                r.Numero, r.DateDemande, DocumentReference = r.Document.Reference, r.Demandeur.Prenom, r.Demandeur.Nom,
                RequesterDirection = r.Demandeur.Direction.Nom, DocumentDirection = r.Document.Direction.Nom
            })
            .ToListAsync(cancellationToken);
        var stale = staleRows
            .Select(r => new StaleRequest(r.Numero, r.DocumentReference, $"{r.Prenom} {r.Nom}".Trim(), r.RequesterDirection, r.DocumentDirection,
                r.DateDemande, (int)Math.Floor((now - r.DateDemande).TotalDays)))
            .ToList();

        return new AccessRequestResult(period,
            rows.Count(r => r.Statut == StatutDemandeAcces.EnAttente), rows.Count(r => r.Statut == StatutDemandeAcces.Acceptee),
            rows.Count(r => r.Statut == StatutDemandeAcces.Refusee && !r.AutoClosed),
            rows.Count(r => r.AutoClosed), rows.Count(r => r.Statut == StatutDemandeAcces.Revoquee),
            Median(treated), treated.Count == 0 ? null : treated.Max(), stale);
    }
}
