using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.Services.Compliance;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ged_banque.Controllers;

/// <summary>
/// The « Conformité » page of the IT administrator: two reports over a period (access
/// requests, audit summary), each with a CSV export. Every report runs as the signed-in administrator through the services
/// (<see cref="AccessSubject"/>, the access policy); viewing and exporting are audited.
/// </summary>
[Authorize(Roles = RoleNames.AdministrateurIT)]
[Route("Conformite")]
public sealed class ComplianceReportsController(
    IAccessRequestReport accessRequests, IAuditSummaryReport journal,
    IComplianceReportRecorder recorder, ICurrentUser currentUser, TimeProvider time) : Controller
{
    // GET /Conformite?du=yyyy-MM-dd&au=yyyy-MM-dd&rapport=acces|journal
    // An invalid period shows its error and the report of the default period (never a 500).
    [HttpGet("")]
    public async Task<IActionResult> Index(string? du, string? au, string? rapport, CancellationToken cancellationToken)
    {
        var subject = await currentUser.GetSubjectAsync();
        if (subject is null) return Challenge();

        var kind = ComplianceReportKinds.FromSlug(rapport);
        var today = time.GetLocalNow().DateTime.Date;
        ReportPeriod.TryCreate(du, au, today, out var period, out var error);
        var report = await BuildAsync(kind, subject, period, cancellationToken);
        await recorder.RecordAsync(subject, kind, period, exported: false, cancellationToken);
        return View(new ComplianceReportsViewModel(kind, period, error, du, au, report, today));
    }

    // GET /Conformite/Csv?du&au&rapport: the same report for a spreadsheet (UTF-8 with BOM, ";", formulas neutralized).
    // A refused period goes back to the page, which says why: nothing is exported for a period nobody chose.
    [HttpGet("Csv")]
    public async Task<IActionResult> Csv(string? du, string? au, string? rapport, CancellationToken cancellationToken)
    {
        var subject = await currentUser.GetSubjectAsync();
        if (subject is null) return Challenge();

        var kind = ComplianceReportKinds.FromSlug(rapport);
        if (!ReportPeriod.TryCreate(du, au, time.GetLocalNow().DateTime, out var period, out _))
            return RedirectToAction(nameof(Index), new { du, au, rapport = kind.Slug() });

        var report = await BuildAsync(kind, subject, period, cancellationToken);
        var generatedAt = time.GetLocalNow().DateTime;
        var bytes = ComplianceCsv.Build(report, period.Label, generatedAt);
        await recorder.RecordAsync(subject, kind, period, exported: true, cancellationToken);
        return File(bytes, "text/csv; charset=utf-8", ComplianceCsv.FileName(kind, period, generatedAt));
    }

    private Task<IComplianceReport> BuildAsync(ComplianceReportKind kind, AccessSubject subject, ReportPeriod period, CancellationToken cancellationToken) =>
        kind switch
        {
            ComplianceReportKind.Journal => Wrap(journal.BuildAsync(subject, period, cancellationToken)),
            _ => Wrap(accessRequests.BuildAsync(subject, period, cancellationToken))
        };

    private static async Task<IComplianceReport> Wrap<T>(Task<T> task) where T : IComplianceReport => await task;
}
