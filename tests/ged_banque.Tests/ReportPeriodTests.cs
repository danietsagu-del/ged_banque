using ged_banque.Services.Compliance;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The rule of the period of a compliance report (pure: no database, no host).</summary>
public sealed class ReportPeriodTests
{
    private static readonly DateTime Today = new(2026, 11, 20, 15, 30, 0);

    [Fact]
    public void Nothing_given_is_the_last_30_days_ending_today()
    {
        Assert.True(ReportPeriod.TryCreate(null, null, Today, out var period, out var error));
        Assert.Null(error);
        Assert.Equal(new DateTime(2026, 10, 22), period.From);
        Assert.Equal(new DateTime(2026, 11, 20), period.To);
        Assert.Equal(30, period.Days);
        Assert.Equal(ReportPeriod.Default(Today), period);
        Assert.True(ReportPeriod.TryCreate("", "  ", Today, out var blank, out _));
        Assert.Equal(period, blank);
    }

    [Fact]
    public void A_missing_end_takes_its_default()
    {
        Assert.True(ReportPeriod.TryCreate("2026-11-01", null, Today, out var fromOnly, out _));
        Assert.Equal(new ReportPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 20)), fromOnly);

        Assert.True(ReportPeriod.TryCreate(null, "2026-11-10", Today, out var toOnly, out _));
        Assert.Equal(new ReportPeriod(new DateTime(2026, 10, 12), new DateTime(2026, 11, 10)), toOnly);
    }

    [Fact]
    public void From_after_to_is_refused_and_the_default_period_is_given_back()
    {
        Assert.False(ReportPeriod.TryCreate("2026-11-10", "2026-11-09", Today, out var period, out var error));
        Assert.Equal(ReportPeriod.Default(Today), period);
        Assert.Equal("La date de début doit précéder la date de fin.", error);
        Assert.True(ReportPeriod.TryCreate("2026-11-10", "2026-11-10", Today, out var oneDay, out _)); // one day is a period
        Assert.Equal(1, oneDay.Days);
    }

    [Fact]
    public void An_end_after_today_is_refused()
    {
        Assert.False(ReportPeriod.TryCreate("2026-11-01", "2026-11-21", Today, out var period, out var error));
        Assert.Equal(ReportPeriod.Default(Today), period);
        Assert.Equal("La date de fin ne peut pas être dans le futur.", error);
        Assert.True(ReportPeriod.TryCreate("2026-11-01", "2026-11-20", Today, out _, out _)); // today itself is allowed
    }

    [Fact]
    public void At_most_366_days_are_allowed()
    {
        // 2026-11-20 minus 365 days = 2025-11-20: 366 days both ends included.
        Assert.True(ReportPeriod.TryCreate("2025-11-20", "2026-11-20", Today, out var allowed, out _));
        Assert.Equal(366, allowed.Days);

        Assert.False(ReportPeriod.TryCreate("2025-11-19", "2026-11-20", Today, out var period, out var error));
        Assert.Equal(ReportPeriod.Default(Today), period);
        Assert.Equal("La période ne peut pas dépasser 366 jours.", error);
    }

    [Theory]
    [InlineData("hier")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-30")]
    [InlineData("20/11/2026")]
    public void Anything_that_is_not_an_iso_date_is_refused_never_thrown(string text)
    {
        Assert.False(ReportPeriod.TryCreate(text, null, Today, out var period, out var error));
        Assert.Equal(ReportPeriod.Default(Today), period);
        Assert.NotNull(error);
        Assert.False(ReportPeriod.TryCreate(null, text, Today, out _, out _));
    }

    [Theory]
    [InlineData(null, "0001-01-05")]   // used to throw: the default start 29 days before au underflowed the calendar
    [InlineData("0001-01-01", null)]
    [InlineData("0001-01-01", "0001-01-05")]
    [InlineData("1899-12-31", "1900-01-05")]
    [InlineData("2025-11-01", "0001-01-05")]
    public void A_date_before_1900_is_refused_before_any_arithmetic_never_thrown(string? du, string? au)
    {
        Assert.False(ReportPeriod.TryCreate(du, au, Today, out var period, out var error));
        Assert.Equal(ReportPeriod.Default(Today), period);
        Assert.Equal("Date invalide.", error);
    }

    [Fact]
    public void Last_years_evidence_is_a_valid_period_only_its_length_is_bounded()
    {
        Assert.True(ReportPeriod.TryCreate("2025-01-01", "2025-01-31", Today, out var lastYear, out var error));
        Assert.Null(error);
        Assert.Equal(new ReportPeriod(new DateTime(2025, 1, 1), new DateTime(2025, 1, 31)), lastYear);
        Assert.True(ReportPeriod.TryCreate(null, "2024-06-30", Today, out var onlyEnd, out _)); // du defaults to 29 days before
        Assert.Equal(new DateTime(2024, 6, 1), onlyEnd.From);
        Assert.True(ReportPeriod.TryCreate("1900-01-01", "1900-01-05", Today, out _, out _)); // the earliest date itself

        // The length rule still holds for an old period.
        Assert.False(ReportPeriod.TryCreate("2023-01-01", "2024-01-31", Today, out _, out var tooLong));
        Assert.Equal("La période ne peut pas dépasser 366 jours.", tooLong);
    }

    [Fact]
    public void The_end_day_is_inclusive_the_whole_day_counts()
    {
        var period = new ReportPeriod(new DateTime(2026, 11, 1), new DateTime(2026, 11, 3));

        Assert.True(period.Contains(new DateTime(2026, 11, 1, 0, 0, 0)));
        Assert.True(period.Contains(new DateTime(2026, 11, 3, 23, 59, 59)));
        Assert.False(period.Contains(new DateTime(2026, 11, 4, 0, 0, 0)));
        Assert.False(period.Contains(new DateTime(2026, 10, 31, 23, 59, 59)));
        Assert.Equal(new DateTime(2026, 11, 4), period.EndExclusive);
        Assert.Equal("du 01/11/2026 au 03/11/2026", period.Label);
    }
}
