using ged_banque.Options;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ged_banque.Tests.Infrastructure;

/// <summary>
/// Hosts the real application against a dedicated LocalDB database and a temporary storage root.
/// Settings go through <c>UseSetting</c> (never environment variables, which are process-wide).
/// Overrides for settings introduced by later plan items (key folder, rate limiter, antivirus) are added by
/// the item that creates the setting.
/// </summary>
public sealed class GedWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _storageRoot;
    private readonly IReadOnlyDictionary<string, string> _extraSettings;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly List<(LogLevel Level, string Message)> _logEntries = [];

    public GedWebApplicationFactory(
        string connectionString, string storageRoot, IReadOnlyDictionary<string, string>? extraSettings = null,
        Action<IServiceCollection>? configureServices = null)
    {
        _configureServices = configureServices;
        _connectionString = connectionString;
        _storageRoot = storageRoot;
        _extraSettings = extraSettings ?? new Dictionary<string, string>();

        // A fake clock that starts "now" (a clock frozen in the year 2000 would expire every cookie) and
        // uses the production time zone (WAT, UTC+1, no daylight saving time).
        Clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        Clock.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("W. Central Africa Standard Time"));
    }

    /// <summary>The clock used by the application and the hosted services.</summary>
    public FakeTimeProvider Clock { get; }

    /// <summary>Every log entry written by the application since the host was created.</summary>
    public IReadOnlyList<(LogLevel Level, string Message)> LogEntries
    {
        get { lock (_logEntries) return _logEntries.ToList(); }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
        builder.UseSetting("StockageFichiers:CheminRacine", _storageRoot);
        builder.UseSetting("Seed:ReferenceData", "true"); // the tests rely on the example directions, types and categories
        builder.UseSetting("Email:Actif", "false");
        builder.UseSetting("Email:PublicBaseUrl", "https://ged.test");
        builder.UseSetting("Security:AdminMfaRequired", "false"); // the MFA tests switch it back on
        builder.UseSetting("Security:HumanResourcesMfaRequired", "false");
        // The test databases run with full rights: the insert-only check of the audit tables has its own test.
        builder.UseSetting("Audit:RequireWriteOnly", "false");

        // Background tasks are switched off through their own options (never by removing hosted services,
        // which would also remove the web host).
        builder.UseSetting("BackgroundServices:EmailDispatchEnabled", "false");
        builder.UseSetting("BackgroundServices:TemporaryCopyPurgeEnabled", "false");
        builder.UseSetting("BackgroundServices:StorageScanEnabled", "false");
        builder.UseSetting("BackgroundServices:NotificationPurgeEnabled", "false");

        // The sign-in limiter is raised so that tests are never throttled; tests of the limiter lower it again.
        builder.UseSetting("RateLimiting:LoginPermitLimit", "100000");

    // Technical log files go to one shared temporary folder (never inside the storage root, which some tests inventory); no Event Log.
        builder.UseSetting("Journalisation:Dossier", Path.Combine(Path.GetTempPath(), "ged_banque_tests_logs"));
        builder.UseSetting("Journalisation:EventLog", "false");

        foreach (var (key, value) in _extraSettings)
            builder.UseSetting(key, value);

        // Only the capturing provider: the default Windows Event Log provider is disposed with the host and may be
        // written to after that, which made shutdown tests flaky.
        builder.ConfigureLogging(logging => { logging.ClearProviders(); logging.AddProvider(new CapturingLoggerProvider(_logEntries)); });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            // The production configuration rules do not apply to the test host (a deployed host cannot do this).
            services.RemoveAll<IStartupConfigurationValidator>();
            services.AddSingleton<IStartupConfigurationValidator, NoConfigurationValidation>();

            _configureServices?.Invoke(services);
        });
    }

    /// <summary>HTTPS base address (Secure cookies), no automatic redirects, cookies handled.</summary>
    public HttpClient CreateAppClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    private sealed class CapturingLoggerProvider(List<(LogLevel Level, string Message)> entries) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(entries);

        public void Dispose() { }

        private sealed class CapturingLogger(List<(LogLevel Level, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                lock (entries) entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class NoConfigurationValidation : IStartupConfigurationValidator
    {
        public IReadOnlyList<string> Validate() => [];
    }
}
