using System.Globalization;

namespace ged_banque.Services.Compliance;

/// <summary>
/// The period of a compliance report: whole local days, both ends included. The rule lives here and nowhere else: from not after
/// to, to not after today, at most <see cref="MaxDays"/> days; a missing end takes its default (to = today, from = 29 days before
/// to, so the default period is the last 30 days ending today).
/// </summary>
public sealed record ReportPeriod(DateTime From, DateTime To)
{
    public const int DefaultDays = 30;
    public const int MaxDays = 366;

    /// <summary>The earliest date a period may name.</summary>
    public static readonly DateTime MinDate = new(1900, 1, 1);

    /// <summary>The first instant of the period (midnight of the first day).</summary>
    public DateTime Start => From.Date;

    /// <summary>The first instant AFTER the period (midnight of the day after the last one): the whole last day counts.</summary>
    public DateTime EndExclusive => To.Date.AddDays(1);

    /// <summary>The number of days, both ends included.</summary>
    public int Days => (To.Date - From.Date).Days + 1;

    public bool Contains(DateTime moment) => moment >= Start && moment < EndExclusive;

    /// <summary>The last 30 days ending today.</summary>
    public static ReportPeriod Default(DateTime today) => new(today.Date.AddDays(1 - DefaultDays), today.Date);

    /// <summary>"du 01/11/2026 au 30/11/2026", as the page and the export audit line write it.</summary>
    public string Label => string.Create(CultureInfo.InvariantCulture, $"du {From:dd/MM/yyyy} au {To:dd/MM/yyyy}");

    /// <summary>
    /// True when the period is valid. Otherwise false, <paramref name="period"/> is the default period and
    /// <paramref name="error"/> says why in French (the page shows it, never a 500). Dates are yyyy-MM-dd, as a date input sends them.
    /// </summary>
    public static bool TryCreate(string? du, string? au, DateTime today, out ReportPeriod period, out string? error)
    {
        today = today.Date;
        period = Default(today);
        error = null;

        if (!TryParse(du, out var from) || !TryParse(au, out var to))
        {
            error = "Les dates doivent être au format jj/mm/aaaa.";
            return false;
        }

        // Dates before MinDate are refused BEFORE any date arithmetic (a default start 29 days before 0001-01-05 would underflow the
        // calendar). Any later date is fine: last year's evidence is a legitimate request, the length rule bounds the period.
        if (from < MinDate || to < MinDate)
        {
            error = "Date invalide.";
            return false;
        }

        var end = to ?? today;
        var start = from ?? (to is null ? today.AddDays(1 - DefaultDays) : end.AddDays(1 - DefaultDays));
        if (start > end)
        {
            error = "La date de début doit précéder la date de fin.";
            return false;
        }
        if (end > today)
        {
            error = "La date de fin ne peut pas être dans le futur.";
            return false;
        }
        if ((end - start).Days + 1 > MaxDays)
        {
            error = $"La période ne peut pas dépasser {MaxDays} jours.";
            return false;
        }

        period = new ReportPeriod(start, end);
        return true;
    }

    // Missing (null or blank) is fine and means "the default"; anything else must be a real yyyy-MM-dd date.
    private static bool TryParse(string? text, out DateTime? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!DateTime.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        date = parsed.Date;
        return true;
    }
}
