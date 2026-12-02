using ged_banque.Options;
using ged_banque.Security;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The password limits of administrator logins (per address and per account) and the start-up warning about the second factor.</summary>
public sealed class AdminLoginLimiterTests
{
    private static (AdminLoginLimiter Limiter, FakeTimeProvider Clock) NewLimiter(int accountMax = 20)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var options = Microsoft.Extensions.Options.Options.Create(new SecurityOptions { AdminAccountMaxFailuresPerHour = accountMax });
        return (new AdminLoginLimiter(clock, options), clock);
    }

    [Fact]
    public void Five_failures_from_one_address_block_that_address_only()
    {
        var (limiter, _) = NewLimiter();

        for (var i = 0; i < 4; i++) Assert.False(limiter.RecordFailure("admin", "10.20.1.1"));
        Assert.True(limiter.RecordFailure("admin", "10.20.1.1")); // the fifth blocks and raises the alarm

        Assert.True(limiter.IsBlocked("admin", "10.20.1.1"));
        Assert.False(limiter.IsBlocked("admin", "10.20.1.2"));
        Assert.False(limiter.IsBlocked("other", "10.20.1.1"));
    }

    [Fact]
    public void Failures_spread_over_many_addresses_block_the_account_for_every_address()
    {
        var (limiter, _) = NewLimiter(accountMax: 20);

        var alarms = 0;
        for (var i = 0; i < 20; i++)
            if (limiter.RecordFailure("admin", $"10.20.3.{i % 10}")) alarms++; // 2 per address: never 5

        Assert.Equal(1, alarms);                              // raised once, by the 20th failure
        Assert.True(limiter.IsBlocked("admin", "10.20.9.9")); // an address that never failed is refused too
        Assert.False(limiter.IsBlocked("other", "10.20.9.9"));
    }

    [Fact]
    public void The_account_ceiling_is_a_setting()
    {
        var (limiter, _) = NewLimiter(accountMax: 3);

        limiter.RecordFailure("admin", "10.20.1.1");
        limiter.RecordFailure("admin", "10.20.1.2");
        Assert.False(limiter.IsBlocked("admin", "10.20.1.3"));
        Assert.True(limiter.RecordFailure("admin", "10.20.1.3"));
        Assert.True(limiter.IsBlocked("admin", "10.20.1.4"));
    }

    [Fact]
    public void The_address_block_ends_after_15_minutes_and_the_account_block_after_an_hour()
    {
        var (limiter, clock) = NewLimiter(accountMax: 6);
        for (var i = 0; i < 5; i++) limiter.RecordFailure("admin", "10.20.1.1");
        Assert.True(limiter.IsBlocked("admin", "10.20.1.1"));

        clock.Advance(AdminLoginLimiter.Window + TimeSpan.FromSeconds(1));
        Assert.False(limiter.IsBlocked("admin", "10.20.1.1")); // the pair is free, the account has 5 of 6 in the hour

        limiter.RecordFailure("admin", "10.20.1.2");           // the 6th failure within the hour
        Assert.True(limiter.IsBlocked("admin", "10.20.1.3"));

        clock.Advance(AdminLoginLimiter.AccountWindow + TimeSpan.FromSeconds(1));
        Assert.False(limiter.IsBlocked("admin", "10.20.1.3"));
    }

    [Fact]
    public void A_successful_sign_in_clears_both_counters()
    {
        var (limiter, _) = NewLimiter(accountMax: 6);
        for (var i = 0; i < 4; i++) limiter.RecordFailure("admin", "10.20.1.1");

        limiter.Reset("admin", "10.20.1.1");

        for (var i = 0; i < 4; i++) limiter.RecordFailure("admin", "10.20.1.2");
        Assert.False(limiter.IsBlocked("admin", "10.20.1.3")); // 4 since the reset, not 8
    }

    [Theory]
    [InlineData("false", true)]
    [InlineData("true", false)]
    public async Task The_start_up_log_says_when_administrators_have_no_second_factor(string required, bool warned)
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["Security:AdminMfaRequired"] = required });
        _ = host.Factory.Server;

        Assert.Equal(warned, host.Factory.LogEntries.Any(e =>
            e.Level == LogLevel.Warning && e.Message.Contains("second factor is not required for administrators")));
    }
}
