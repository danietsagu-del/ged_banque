using ged_banque.Data;
using ged_banque.Models.Enums;

namespace ged_banque.Services.Compliance;

/// <summary>Writes the audit line of a view (<c>ComplianceReportViewed</c>) or of an export (<c>ExportationListe</c>) of a report.</summary>
public interface IComplianceReportRecorder
{
    Task RecordAsync(AccessSubject subject, ComplianceReportKind kind, ReportPeriod period, bool exported, CancellationToken cancellationToken = default);
}

public sealed class ComplianceReportRecorder(ApplicationDbContext db, IAuditService audit, ICurrentUser currentUser) : IComplianceReportRecorder
{
    public async Task RecordAsync(AccessSubject subject, ComplianceReportKind kind, ReportPeriod period, bool exported,
        CancellationToken cancellationToken = default)
    {
        var type = exported ? TypeActionAudit.ExportationListe : TypeActionAudit.ComplianceReportViewed;
        string target = $"Conformité : {kind.Title()}";
        string scope = "période " + period.Label;
        string details = (exported ? "Export du rapport, " : "Consultation du rapport, ") + scope + ".";

        // The actor is the person's Employe, or their account when they have none (an administrator): never "Inconnu".
        if (await currentUser.GetEmployeAsync() is { } employe)
            await audit.JournaliserAsync(employe, type, target, details);
        else
            await audit.JournaliserAsync(await db.Users.FindAsync([subject.UserId], cancellationToken), type, target, details);
    }
}
