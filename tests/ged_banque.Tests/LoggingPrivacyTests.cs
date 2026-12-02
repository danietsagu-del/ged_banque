using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.4: whatever the application logs, no password, token, reset link, e-mail body or full recipient address appears.</summary>
public sealed class LoggingPrivacyTests
{
    private sealed class MemorySink : ILogEventSink
    {
        private readonly List<string> _lines = [];

        public void Emit(LogEvent logEvent)
        {
            var text = logEvent.RenderMessage() + " " + string.Join(" ", logEvent.Properties.Select(p => p.Key + "=" + p.Value)) + " " + logEvent.Exception;
            lock (_lines) _lines.Add(text);
        }

        public string All { get { lock (_lines) return string.Join("\n", _lines); } }
    }

    private const string WrongPassword = "Wr0ng-Marker#Pass9";
    private const string BodySecret = "CORPS-SECRET-abcdef";
    private const string Recipient = "jean.dupont@africagoldenbank.com";

    [Fact]
    public async Task Logs_hold_no_password_token_link_body_or_full_address_but_do_record_the_requests()
    {
        var sink = new MemorySink();
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["Email:Actif"] = "true", ["Email:Hote"] = "127.0.0.1", ["Email:Port"] = "1", ["Email:SendTimeoutSeconds"] = "3" },
            services =>
            {
                services.AddSingleton<ILogEventSink>(sink);
                services.AddSingleton<ILoggerProvider>(sp => new SerilogLoggerProvider(sp.GetRequiredService<Serilog.ILogger>(), dispose: false));
            });
        var client = host.Factory.CreateAppClient();

        // 1. Failed sign-ins (unknown account and known account) with a distinctive wrong password.
        await AccessByDefaultTests.PostLoginAsync(client, "inconnu@africagoldenbank.com", WrongPassword);
        string token, userId;
        using (var scope = host.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser { UserName = Recipient, Email = Recipient, EstActif = true };
            Assert.True((await users.CreateAsync(user, "Initial#Pass12345")).Succeeded);
            await AccessByDefaultTests.PostLoginAsync(client, Recipient, WrongPassword);

            // 2. A password link, opened by its URL (the token travels in the query string).
            var link = await scope.ServiceProvider.GetRequiredService<IPasswordSetupLinkService>().IssueAsync(user, SetupLinkChannel.Screen);
            var query = System.Web.HttpUtility.ParseQueryString(new Uri(link.Url).Query);
            token = query["token"]!;
            userId = query["userId"]!;
            await client.GetAsync($"/Account/SetPassword?userId={userId}&token={Uri.EscapeDataString(token)}");

            // 3. An e-mail whose delivery fails (nothing listens on the port): the failure path logs too.
            await scope.ServiceProvider.GetRequiredService<IServiceEmail>().EnvoyerAsync(Recipient, "Sujet de test", BodySecret);
        }

        var logs = sink.All;
        Assert.DoesNotContain(WrongPassword, logs);
        Assert.DoesNotContain(token, logs);
        Assert.DoesNotContain(Uri.EscapeDataString(token), logs);
        Assert.DoesNotContain(BodySecret, logs);
        Assert.DoesNotContain(Recipient, logs);
        Assert.Contains("j***@africagoldenbank.com", logs);  // the failure was logged, with the masked recipient
        Assert.Contains("/Account/SetPassword", logs);       // the request was logged, path only
        Assert.DoesNotContain("token=", logs);
    }

    // The relay's refusal text repeats the address ("550 Mailbox x@y unavailable"): the exception object must never be logged.
    [Fact]
    public async Task A_relay_refusal_that_repeats_the_address_does_not_leak_it_into_the_logs()
    {
        using var relay = new FakeSmtpServer { RejectRecipients = true };
        var sink = new MemorySink();
        await using var host = await IsolatedHost.CreateAsync(
            new Dictionary<string, string> { ["Email:Actif"] = "true", ["Email:Hote"] = "127.0.0.1", ["Email:Port"] = relay.Port.ToString() },
            services =>
            {
                services.AddSingleton<ILogEventSink>(sink);
                services.AddSingleton<ILoggerProvider>(sp => new SerilogLoggerProvider(sp.GetRequiredService<Serilog.ILogger>(), dispose: false));
            });
        _ = host.Factory.Server;

        using (var scope = host.Services.CreateScope())
        {
            var failure = await scope.ServiceProvider.GetRequiredService<IServiceEmail>().EnvoyerAsync(Recipient, "Sujet", BodySecret);
            Assert.NotNull(failure); // the relay really refused
        }

        Assert.DoesNotContain(Recipient, sink.All);
        Assert.Contains("j***@africagoldenbank.com", sink.All);
    }

    [Fact]
    public void Log_files_are_JSON_shared_and_rolled_when_they_reach_the_size_limit()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ged_logs_" + Guid.NewGuid().ToString("N"));
        try
        {
            var logger = (Logger)LoggingSetup.Create(new ged_banque.Options.LoggingOptions { Folder = folder, EventLog = false, MaxFileSizeMegabytes = 1 }, isDevelopment: false);
            var filler = new string('x', 10_000);
            for (var i = 0; i < 300; i++) logger.Information("Line {Number} {Filler}", i, filler); // about 3 MB
            logger.Dispose();

            var files = Directory.GetFiles(folder, "ged_banque-*.json");
            Assert.True(files.Length >= 3, "files: " + files.Length);
            Assert.All(files, f => Assert.True(new FileInfo(f).Length <= 1024 * 1024 + 20_000));
            using var first = new FileStream(files[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Assert.StartsWith("{\"@t\"", new StreamReader(first).ReadLine());
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData("jean.dupont@banque.com", "j***@banque.com")]
    [InlineData("a@b.c", "a***@b.c")]
    [InlineData("sans-arobase", "***")]
    [InlineData("@banque.com", "***")]
    [InlineData("", "(vide)")]
    [InlineData(null, "(vide)")]
    public void Recipients_are_masked(string? address, string expected) => Assert.Equal(expected, LogMasking.Email(address));
}
