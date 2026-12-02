using ged_banque.Data;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services.Compliance;

/// <summary>Audit lines of one action type in the period.</summary>
public sealed record AuditActionCount(TypeActionAudit Type, string Label, int Count);

/// <summary>Anomalies of one type in the period, split resolved / unresolved.</summary>
public sealed record AnomalyCount(TypeAnomalie Type, string Label, int Resolved, int Unresolved)
{
    public int Total => Resolved + Unresolved;
}

/// <summary>« Journal »: what the audit log and the anomaly log hold for the period, by type.</summary>
public sealed record AuditSummaryResult(
    ReportPeriod Period, IReadOnlyList<AuditActionCount> Actions, int Failures, IReadOnlyList<AnomalyCount> Anomalies) : IComplianceReport
{
    public ComplianceReportKind Kind => ComplianceReportKind.Journal;
    public string Caption => "Lignes du journal d'audit et anomalies, par type";
    public string? Note => "Les chiffres portent sur la période choisie.";
    public string EmptyMessage => "Aucune ligne du journal ni aucune anomalie sur cette période.";

    public int TotalActions => Actions.Sum(a => a.Count);
    public int UnresolvedAnomalies => Anomalies.Sum(a => a.Unresolved);

    public IReadOnlyList<ReportFigure> Figures =>
    [
        new("Lignes du journal d'audit", ReportText.Number(TotalActions)),
        new("Actions en échec", ReportText.Number(Failures)),
        new("Anomalies", ReportText.Number(Anomalies.Sum(a => a.Total))),
        new("Anomalies non résolues", ReportText.Number(UnresolvedAnomalies))
    ];

    public ReportTable Table => new(
        ["Catégorie", "Libellé", "Nombre", "Résolues", "Non résolues"],
        Actions.Select(a => (IReadOnlyList<string>)["Action", a.Label, ReportText.Number(a.Count), "", ""])
            .Concat(Anomalies.Select(a => (IReadOnlyList<string>)
                ["Anomalie", a.Label, ReportText.Number(a.Total), ReportText.Number(a.Resolved), ReportText.Number(a.Unresolved)]))
            .ToList());
}

public interface IAuditSummaryReport
{
    Task<AuditSummaryResult> BuildAsync(AccessSubject subject, ReportPeriod period, CancellationToken cancellationToken = default);
}

/// <summary>The French label of an anomaly type (the audit actions use <see cref="AuditLabels"/>).</summary>
public static class AnomalyLabels
{
    public static string For(TypeAnomalie type) => type switch
    {
        TypeAnomalie.ReferenceDoublon => "Référence en double",
        TypeAnomalie.FichierInterdit => "Fichier interdit",
        TypeAnomalie.AccesNonAutorise => "Accès non autorisé",
        TypeAnomalie.DocumentObsolete => "Document obsolète",
        TypeAnomalie.TentativeModification => "Tentative de modification",
        TypeAnomalie.LeakedPasswordRemoved => "Mot de passe compromis retiré",
        TypeAnomalie.IncoherenceStockage => "Incohérence du stockage",
        TypeAnomalie.AntivirusInactif => "Antivirus inactif",
        TypeAnomalie.EmpreinteNonConforme => "Empreinte de fichier non conforme",
        _ => type.ToString()
    };
}

/// <summary>The audit and anomaly logs are for the administrator alone: any other subject gets an empty report.</summary>
public sealed class AuditSummaryReport(ApplicationDbContext db) : IAuditSummaryReport
{
    public async Task<AuditSummaryResult> BuildAsync(AccessSubject subject, ReportPeriod period, CancellationToken cancellationToken = default)
    {
        if (!subject.MayAccessDocuments || !subject.IsAdmin) return new AuditSummaryResult(period, [], 0, []);

        var start = period.Start;
        var end = period.EndExclusive;

        var actionRows = await db.AuditLogs.AsNoTracking()
            .Where(a => a.DateHeure >= start && a.DateHeure < end)
            .GroupBy(a => a.TypeAction)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        int failures = await db.AuditLogs.AsNoTracking()
            .CountAsync(a => a.DateHeure >= start && a.DateHeure < end && a.Resultat != ResultatAudit.Succes, cancellationToken);
        var anomalyRows = await db.AnomaliesLog.AsNoTracking()
            .Where(a => a.DateHeure >= start && a.DateHeure < end)
            .GroupBy(a => new { a.TypeAnomalie, a.EstResolue })
            .Select(g => new { g.Key.TypeAnomalie, g.Key.EstResolue, Count = g.Count() })
            .ToListAsync(cancellationToken);

        var actions = actionRows
            .Select(r => new AuditActionCount(r.Type, AuditLabels.For(r.Type), r.Count))
            .OrderByDescending(a => a.Count).ThenBy(a => a.Label, StringComparer.CurrentCulture).ToList();
        var anomalies = anomalyRows.GroupBy(r => r.TypeAnomalie)
            .Select(g => new AnomalyCount(g.Key, AnomalyLabels.For(g.Key),
                g.Where(r => r.EstResolue).Sum(r => r.Count), g.Where(r => !r.EstResolue).Sum(r => r.Count)))
            .OrderByDescending(a => a.Total).ThenBy(a => a.Label, StringComparer.CurrentCulture).ToList();
        return new AuditSummaryResult(period, actions, failures, anomalies);
    }
}
