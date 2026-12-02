using System.Net;
using System.Net.Sockets;
using ged_banque.Options;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.pre, PR 3: minimum hardening of the e-mail queue.</summary>
public sealed class EmailQueueTests
{
    private const int Waiting = 0, Sent = 2;

    private static readonly Dictionary<string, string> DispatchOn = new()
    {
        ["BackgroundServices:EmailDispatchEnabled"] = "true",
        ["Email:IntervalleExpeditionSecondes"] = "1"
    };

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private sealed class RecordingEmail(Func<string, Task<int>> statusOf) : IServiceEmail
    {
        public bool IsActive => true;
        public List<(string Subject, int PreviousStatus)> Sends { get; } = [];

        public async Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default)
        {
            // When a message leaves, the message that left just before it must already be recorded as sent in the
            // database. (Compared in arrival order: the fake clock gives every row the same creation date.)
            string? previousSubject;
            lock (Sends) previousSubject = Sends.Count == 0 ? null : Sends[^1].Subject;

            var previous = previousSubject is null ? -1 : await statusOf(previousSubject);
            lock (Sends) Sends.Add((sujet, previous));
            return null;
        }
    }

    private static async Task EnqueueAsync(IsolatedHost host, string subject, string body)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IFileCourriels>().EnfilerAsync("agent@africagoldenbank.com", subject, body);
    }

    private static async Task RunPassesAsync(IsolatedHost host, int passes = 3)
    {
        for (var i = 0; i < passes; i++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(400);
        }
    }

    [Fact]
    public async Task With_the_email_section_inactive_nothing_is_marked_as_sent_and_no_body_is_logged()
    {
        await using var host = await IsolatedHost.CreateAsync(DispatchOn);
        _ = host.Factory.Server;
        var body = "SECRET-BODY-" + Guid.NewGuid().ToString("N");
        await EnqueueAsync(host, "s1", body);

        await RunPassesAsync(host);

        Assert.Equal(Waiting, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants] WHERE [Sujet] = 's1'"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT [NombreTentatives] FROM [CourrielsSortants] WHERE [Sujet] = 's1'"));
        Assert.DoesNotContain(host.Factory.LogEntries, e => e.Message.Contains(body));
    }

    [Fact]
    public async Task The_inactive_sender_logs_the_masked_recipient_and_subject_but_never_the_body()
    {
        var logger = new ListLogger<ServiceEmailSmtp>();
        var sender = new ServiceEmailSmtp(Microsoft.Extensions.Options.Options.Create(new EmailOptions { Active = false }), logger);
        var body = "SECRET-BODY-" + Guid.NewGuid().ToString("N");

        var result = await sender.EnvoyerAsync("agent@africagoldenbank.com", "Objet visible", body);

        Assert.False(sender.IsActive);
        Assert.Null(result);
        Assert.Contains(logger.Messages, m => m.Contains("a***@africagoldenbank.com") && m.Contains("Objet visible"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("agent@africagoldenbank.com")); // recipients are masked in logs
        Assert.DoesNotContain(logger.Messages, m => m.Contains(body));
    }

    [Fact]
    public async Task Each_message_is_saved_as_sent_before_the_next_one_leaves_and_its_body_is_cleared()
    {
        IsolatedHost? host = null;
        var fake = new RecordingEmail(subject =>
            host!.ScalarAsync<int>($"SELECT [Statut] FROM [CourrielsSortants] WHERE [Sujet] = '{subject}'"));
        host = await IsolatedHost.CreateAsync(DispatchOn, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(fake);
        });
        await using var disposableHost = host;
        _ = host.Factory.Server;

        foreach (var subject in new[] { "s1", "s2", "s3" })
            await EnqueueAsync(host, subject, "SECRET-" + subject);

        for (var wait = 0; wait < 40 && await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE [Statut] = 2") < 3; wait++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(300);
        }

        Assert.Equal(3, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE [Statut] = 2"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT COUNT(*) FROM [CourrielsSortants] WHERE LEN([Corps]) > 0"));
        lock (fake.Sends)
        {
            Assert.Equal(3, fake.Sends.Count);
            Assert.All(fake.Sends.Skip(1), s => Assert.Equal(Sent, s.PreviousStatus));
        }
    }

    private sealed class ScriptedEmail : IServiceEmail
    {
        public bool IsActive => true;
        public List<string> Sent { get; } = [];

        public Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default)
        {
            lock (Sent) Sent.Add(sujet);
            return Task.FromResult<string?>(sujet.StartsWith("perm") ? ExpeditionCourrielsService.PermanentFailureMarker + "550 mailbox unknown" : null);
        }
    }

    [Fact]
    public async Task An_expired_lease_is_taken_back_a_live_one_is_not_and_a_permanent_refusal_fails_at_once()
    {
        var email = new ScriptedEmail();
        await using var host = await IsolatedHost.CreateAsync(DispatchOn, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(email);
        });
        _ = host.Factory.Server;
        var now = host.Factory.Clock.GetLocalNow().DateTime;
        string At(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss");
        await host.ScalarAsync<int>(
            "INSERT INTO CourrielsSortants (Id, Destinataire, Sujet, Corps, Statut, NombreTentatives, DateProchaineTentative, DateCreation, ReservedAt) VALUES " +
            $"(NEWID(), N'a@x.com', N'abandoned', N'b', 1, 0, '{At(now)}', '{At(now)}', '{At(now.AddHours(-1))}')," +   // EnCours, lease expired
            $"(NEWID(), N'a@x.com', N'alive', N'b', 1, 0, '{At(now)}', '{At(now)}', '{At(now)}')," +                    // EnCours, lease alive
            $"(NEWID(), N'a@x.com', N'perm-refused', N'b', 0, 0, '{At(now)}', '{At(now)}', NULL); SELECT 1");

        await RunPassesAsync(host, 3);

        Assert.Contains("abandoned", email.Sent);                       // taken back after the lease expired
        Assert.DoesNotContain("alive", email.Sent);                     // never taken while its lease is alive
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants] WHERE [Sujet] = 'perm-refused'")); // Echec at once
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT LEN([Corps]) FROM [CourrielsSortants] WHERE [Sujet] = 'perm-refused'")); // nothing kept of a message that never left
        Assert.Contains(host.Factory.LogEntries, e => e.Level == LogLevel.Warning && e.Message.Contains("abandonné"));
        Assert.DoesNotContain(host.Factory.LogEntries, e => e.Message.Contains("a@x.com")); // the recipient is masked in the log
        Assert.Equal(1, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants] WHERE [Sujet] = 'alive'"));        // still EnCours
    }

    private sealed class TransientFailureEmail : IServiceEmail
    {
        public bool IsActive => true;

        public Task<string?> EnvoyerAsync(string destinataire, string sujet, string corps, CancellationToken ct = default) =>
            Task.FromResult<string?>("421 service temporarily unavailable");
    }

    [Fact]
    public async Task A_relay_that_stays_down_is_retried_for_about_three_hours_then_the_message_fails_and_loses_its_body()
    {
        await using var host = await IsolatedHost.CreateAsync(DispatchOn, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(new TransientFailureEmail());
        });
        _ = host.Factory.Server;
        await EnqueueAsync(host, "transient", "SECRET-BODY");

        // The delay doubles from 2 minutes and never exceeds an hour: 2, 4, 8, 16, 32, 60, 60 (8 attempts by default).
        int[] expectedDelays = [2, 4, 8, 16, 32, 60, 60];
        var total = TimeSpan.Zero;
        var advance = TimeSpan.FromSeconds(5);
        for (var attempt = 1; attempt <= 8; attempt++)
        {
            host.Factory.Clock.Advance(advance);
            total += advance;
            for (var wait = 0; wait < 60 && await host.ScalarAsync<int>("SELECT [NombreTentatives] FROM [CourrielsSortants] WHERE [Sujet] = 'transient'") < attempt; wait++)
                await Task.Delay(200);
            Assert.Equal(attempt, await host.ScalarAsync<int>("SELECT [NombreTentatives] FROM [CourrielsSortants] WHERE [Sujet] = 'transient'"));

            if (attempt == 8) break;
            var next = await host.ScalarAsync<DateTime>("SELECT [DateProchaineTentative] FROM [CourrielsSortants] WHERE [Sujet] = 'transient'");
            var delay = (next - host.Factory.Clock.GetLocalNow().DateTime).TotalMinutes;
            Assert.InRange(delay, expectedDelays[attempt - 1] - 0.1, expectedDelays[attempt - 1] + 0.1);
            Assert.True(await host.ScalarAsync<int>("SELECT LEN([Corps]) FROM [CourrielsSortants] WHERE [Sujet] = 'transient'") > 0); // still waiting: the body stays
            advance = TimeSpan.FromMinutes(expectedDelays[attempt - 1]) + TimeSpan.FromSeconds(5);
        }

        Assert.InRange(total.TotalMinutes, 170, 200); // about three hours of relay outage supported
        Assert.Equal(3, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants] WHERE [Sujet] = 'transient'"));
        Assert.Equal(0, await host.ScalarAsync<int>("SELECT LEN([Corps]) FROM [CourrielsSortants] WHERE [Sujet] = 'transient'"));
    }

    [Fact]
    public async Task While_the_schema_is_not_ready_the_queue_waits_quietly_and_resumes_afterwards()
    {
        var email = new ScriptedEmail();
        await using var host = await IsolatedHost.CreateAsync(DispatchOn, services =>
        {
            services.RemoveAll<IServiceEmail>();
            services.AddSingleton<IServiceEmail>(email);
        });
        _ = host.Factory.Server;
        var schema = host.Services.GetRequiredService<ged_banque.Data.SchemaState>();
        schema.IsReady = false; // migrations not applied yet
        await RunPassesAsync(host, 2); // a pass that began before the switch has finished: only then is a message put in the queue
        await EnqueueAsync(host, "waits", "body");

        await RunPassesAsync(host, 4);

        Assert.DoesNotContain("waits", email.Sent);
        Assert.Equal(Waiting, await host.ScalarAsync<int>("SELECT [Statut] FROM [CourrielsSortants] WHERE [Sujet] = 'waits'"));
        Assert.DoesNotContain(host.Factory.LogEntries, e => e.Level >= LogLevel.Error); // no error every minute while waiting

        schema.IsReady = true;
        for (var wait = 0; wait < 40 && !email.Sent.Contains("waits"); wait++)
        {
            host.Factory.Clock.Advance(TimeSpan.FromSeconds(2));
            await Task.Delay(300);
        }

        Assert.Contains("waits", email.Sent);
    }

    [Fact]
    public async Task One_message_gets_a_bounded_time_and_a_timeout_is_a_failed_attempt_not_a_hang()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start(); // accepts connections and never answers: a stuck relay
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;

        var sender = new ServiceEmailSmtp(
            Microsoft.Extensions.Options.Options.Create(new EmailOptions
            {
                Active = true, Host = "127.0.0.1", Port = port, SendTimeoutSeconds = 1
            }),
            new ListLogger<ServiceEmailSmtp>());

        var started = DateTime.UtcNow;
        var result = await sender.EnvoyerAsync("agent@africagoldenbank.com", "Objet", "Corps").WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotNull(result);
        Assert.Contains("Délai", result);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task A_shutdown_during_a_send_is_not_reported_as_a_failed_attempt()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var port = ((IPEndPoint)silent.LocalEndpoint).Port;

        var sender = new ServiceEmailSmtp(
            Microsoft.Extensions.Options.Options.Create(new EmailOptions
            {
                Active = true, Host = "127.0.0.1", Port = port, SendTimeoutSeconds = 60
            }),
            new ListLogger<ServiceEmailSmtp>());
        using var shutdown = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => sender.EnvoyerAsync("agent@africagoldenbank.com", "Objet", "Corps", shutdown.Token).WaitAsync(TimeSpan.FromSeconds(20)));
    }
}
