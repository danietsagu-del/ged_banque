using System.Globalization;
using System.Text;

namespace ged_banque.Services.Compliance;

/// <summary>The reports of the compliance page. The slug is the value of the <c>rapport</c> query parameter.</summary>
public enum ComplianceReportKind { Access, Journal }

public static class ComplianceReportKinds
{
    public static string Slug(this ComplianceReportKind kind) => kind switch
    {
        ComplianceReportKind.Access => "acces",
        _ => "journal"
    };

    /// <summary>The report named by a slug; anything unknown (or missing) is the default report, the access requests.</summary>
    public static ComplianceReportKind FromSlug(string? slug) => slug?.Trim().ToLowerInvariant() switch
    {
        "journal" => ComplianceReportKind.Journal,
        _ => ComplianceReportKind.Access
    };

    /// <summary>The tab label, in French.</summary>
    public static string Title(this ComplianceReportKind kind) => kind switch
    {
        ComplianceReportKind.Access => "Demandes d'accès",
        _ => "Journal"
    };
}

/// <summary>A table of text cells (already formatted): what the page draws and the CSV export writes.</summary>
public sealed record ReportTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>A summary figure shown above the table ("Demandes en attente", "3").</summary>
public sealed record ReportFigure(string Label, string Value);

/// <summary>
/// What every report gives the page and the export: a title, the sentence under it (null when none), the summary figures, the table
/// and the sentence shown when the table is empty. Cells are strings built here, so the page and the CSV can never disagree.
/// </summary>
public interface IComplianceReport
{
    ComplianceReportKind Kind { get; }
    string Caption { get; }
    string? Note { get; }
    IReadOnlyList<ReportFigure> Figures { get; }
    ReportTable Table { get; }
    string EmptyMessage { get; }
}

/// <summary>The text of the numbers and dates of the reports (fr-FR, no thousands separator, never a regional setting).</summary>
public static class ReportText
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public static string Date(DateTime date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    /// <summary>One decimal, comma, as in "66,7".</summary>
    public static string Decimal(decimal value) => value.ToString("0.0", French);

    public static string Percent(decimal value) => Decimal(value) + " %";

    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The CSV of a report: a summary block, the table's caption, then the table, ";" separated, every cell neutralised by <c>DocumentsController.ChampCsv</c>.</summary>
public static class ComplianceCsv
{
    public const string SummaryHeader = "Indicateur;Valeur";

    /// <summary>The file, with its UTF-8 byte order mark. <paramref name="generatedAt"/> is the local time of the export.</summary>
    public static byte[] Build(IComplianceReport report, string periodLabel, DateTime generatedAt)
    {
        var text = new StringBuilder();
        text.Append(SummaryHeader).Append("\r\n");
        Row(text, "Rapport", report.Kind.Title());
        Row(text, "Généré le", generatedAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        Row(text, "Période", periodLabel);
        if (report.Note is { } note) Row(text, "Note", note);
        foreach (var figure in report.Figures) Row(text, figure.Label, figure.Value);
        text.Append("\r\n");
        Line(text, [report.Caption]); // the sentence above the table, as the page shows it
        Line(text, report.Table.Headers);
        foreach (var row in report.Table.Rows) Line(text, row);
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static void Row(StringBuilder text, string label, string value) => Line(text, [label, value]);

    private static void Line(StringBuilder text, IEnumerable<string> cells) =>
        text.Append(string.Join(';', cells.Select(Controllers.DocumentsController.ChampCsv))).Append("\r\n");

    /// <summary>conformite-&lt;rapport&gt;-&lt;du&gt;-&lt;au&gt;.csv (ISO dates).</summary>
    public static string FileName(ComplianceReportKind kind, ReportPeriod period, DateTime generatedAt) =>
        string.Create(CultureInfo.InvariantCulture, $"conformite-{kind.Slug()}-{period.From:yyyy-MM-dd}-{period.To:yyyy-MM-dd}.csv");
}
