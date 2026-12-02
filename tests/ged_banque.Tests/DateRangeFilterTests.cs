using ged_banque.Services;
using Xunit;

namespace ged_banque.Tests;

public class DateRangeFilterTests
{
    private static readonly DateTime D10 = new(2026, 3, 10, 15, 30, 0);
    private static readonly DateTime D12 = new(2026, 3, 12);

    [Fact]
    public void Neither_date_means_no_filter() =>
        Assert.Equal((null, null), DateRangeFilter.Resolve(null, null));

    [Fact]
    public void A_start_date_alone_means_that_day_only() =>
        Assert.Equal((new DateTime(2026, 3, 10), new DateTime(2026, 3, 11)), DateRangeFilter.Resolve(D10, null));

    [Fact]
    public void Both_dates_cover_every_day_from_first_to_last_included() =>
        Assert.Equal((new DateTime(2026, 3, 10), new DateTime(2026, 3, 13)), DateRangeFilter.Resolve(D10, D12));

    [Fact]
    public void An_end_date_alone_means_everything_up_to_that_day() =>
        Assert.Equal((null, new DateTime(2026, 3, 13)), DateRangeFilter.Resolve(null, D12));

    [Fact]
    public void A_reversed_pair_is_put_in_order() =>
        Assert.Equal(DateRangeFilter.Resolve(D10, D12), DateRangeFilter.Resolve(D12, D10));

    [Fact]
    public void The_same_day_twice_is_that_day_only() =>
        Assert.Equal((new DateTime(2026, 3, 10), new DateTime(2026, 3, 11)), DateRangeFilter.Resolve(D10, D10));
}
