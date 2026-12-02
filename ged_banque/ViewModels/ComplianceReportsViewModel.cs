using ged_banque.Services.Compliance;

namespace ged_banque.ViewModels;

/// <summary>The compliance page: the chosen report, the period it covers, the period typed in the form and the error when it was refused.</summary>
public sealed record ComplianceReportsViewModel(
    ComplianceReportKind Kind, ReportPeriod Period, string? PeriodError, string? TypedFrom, string? TypedTo, IComplianceReport Report,
    DateTime Today)
{
    /// <summary>The form shows what the person typed when the period was refused, otherwise the period in force.</summary>
    public string FromValue => PeriodError is null ? Period.From.ToString("yyyy-MM-dd") : TypedFrom ?? string.Empty;
    /// <summary>The latest date the form accepts: today (a period never ends in the future).</summary>
    public string MaxDate => Today.ToString("yyyy-MM-dd");

    public string ToValue => PeriodError is null ? Period.To.ToString("yyyy-MM-dd") : TypedTo ?? string.Empty;
}
