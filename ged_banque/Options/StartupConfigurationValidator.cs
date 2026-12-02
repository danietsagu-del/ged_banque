using System.Net;
using Microsoft.Data.SqlClient;

namespace ged_banque.Options;

/// <summary>
/// Checks the configuration at startup and returns every problem found.
/// In Development only the "remote database" rule applies. In every other environment (Production, staging,
/// acceptance, any unknown name) all rules apply and the application must refuse to start on any error.
/// Tests (environment "Testing") replace this service with a no-op through ConfigureTestServices, which a
/// deployed host cannot do.
/// </summary>
public interface IStartupConfigurationValidator
{
    IReadOnlyList<string> Validate();
}

public sealed class StartupConfigurationValidator(IConfiguration configuration, IHostEnvironment environment)
    : IStartupConfigurationValidator
{
    /// <summary>Marker written in appsettings.Production.json for every value the bank must provide.</summary>
    public const string Placeholder = "<A_RENSEIGNER>";

    /// <summary>The whole reconnection effort of a SQL connection (all attempts included) must stay under this many seconds.</summary>
    public const int MaxConnectionBudgetSeconds = 100;

    public const string SqlApplicationName = "ged_banque";

    private static readonly string[] LocalServerNames = ["(localdb)", "(local)", ".", "localhost", "127.0.0.1", "::1"];

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        if (environment.IsDevelopment())
        {
            // A developer machine must never point at a remote database by accident.
            if (!string.IsNullOrWhiteSpace(connectionString) && !IsLocalServer(connectionString))
                errors.Add("Environment 'Development' with a database that is neither local nor LocalDB is refused.");
            return errors;
        }

        var storage = Bind<FileStorageOptions>(FileStorageOptions.SectionName);
        var import = Bind<ImportOptions>(ImportOptions.SectionName);
        var email = Bind<EmailOptions>(EmailOptions.SectionName);
        var database = Bind<DatabaseOptions>(DatabaseOptions.SectionName);
        var background = Bind<BackgroundServicesOptions>(BackgroundServicesOptions.SectionName);
        var account = Bind<AccountOptions>(AccountOptions.SectionName);
        var security = Bind<SecurityOptions>(SecurityOptions.SectionName);
        var network = Bind<NetworkOptions>(NetworkOptions.SectionName);
        var keys = Bind<AppDataProtectionOptions>(AppDataProtectionOptions.SectionName);
        var audit = Bind<AuditOptions>(AuditOptions.SectionName);
        var seed = Bind<SeedOptions>(SeedOptions.SectionName);

        var contentRoot = environment.ContentRootPath;

        // A value still holding the template marker was never filled in.
        foreach (var entry in configuration.AsEnumerable().Where(e => e.Value?.Contains(Placeholder, StringComparison.Ordinal) == true))
            errors.Add($"{entry.Key} still holds the placeholder {Placeholder}: provide the real value.");

        // Nothing is seeded in production: the initial administrator needs the one direction that is created for him.
        if (seed.ReferenceData)
            errors.Add("Seed:ReferenceData must be false outside Development: the administrator creates the directions, categories and types.");
        // While the Seed section is present (an address is set), it must name the direction to create for him; once the administrator
        // exists the section is removed and nothing is asked.
        if (!string.IsNullOrWhiteSpace(seed.AdminEmail)
            && (string.IsNullOrWhiteSpace(seed.AdminDirectionCode) || string.IsNullOrWhiteSpace(seed.AdminDirectionName)))
            errors.Add("Seed:AdminDirectionCode and Seed:AdminDirectionName must name the direction of the initial administrator (remove the Seed section once he exists).");

        // File storage, import and key ring locations.
        CheckRoot(errors, "StockageFichiers:CheminRacine", storage.RootPath, contentRoot, allowUnc: true);
        CheckRoot(errors, "ImportationHistorique:CheminRacineFichiers", import.FilesRootPath, contentRoot, allowUnc: true);
        CheckRoot(errors, "DataProtection:KeysPath", keys.KeysPath, contentRoot, allowUnc: false);
        if (string.IsNullOrWhiteSpace(keys.ProtectionDescriptor))
            errors.Add("DataProtection:ProtectionDescriptor must be set (DPAPI-NG, for example SID=S-1-5-21-...): the key ring may not stay unprotected outside Development.");
        CheckRoot(errors, "Audit:MirrorFolder", audit.MirrorFolder, contentRoot, allowUnc: false);
        CheckNoOverlap(errors,
            ("StockageFichiers:CheminRacine", storage.RootPath),
            ("ImportationHistorique:CheminRacineFichiers", import.FilesRootPath),
            ("DataProtection:KeysPath", keys.KeysPath),
            ("Audit:MirrorFolder", audit.MirrorFolder));

        // Allowed hosts.
        var allowedHosts = configuration["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Split(';', StringSplitOptions.TrimEntries).Contains("*"))
            errors.Add("AllowedHosts must list the real host names, not '*'.");

        // Database connection.
        CheckConnectionString(errors, connectionString);
        if (database.ApplyMigrationsOnStartup)
            errors.Add("Database:ApplyMigrationsOnStartup must be false: migrations are applied by the deployment bundle.");

        // E-mail.
        if (!email.Active) errors.Add("Email:Actif must be true.");
        if (string.IsNullOrWhiteSpace(email.Host)) errors.Add("Email:Hote (SMTP host) must be set.");
        if (!Uri.TryCreate(email.PublicBaseUrl, UriKind.Absolute, out var publicUrl) || publicUrl.Scheme != Uri.UriSchemeHttps)
            errors.Add("Email:PublicBaseUrl must be an absolute https URL.");

        // Account and alert settings.
        if (account.AllowedEmailDomains.Length == 0 || account.AllowedEmailDomains.Any(string.IsNullOrWhiteSpace))
            errors.Add("Account:AllowedEmailDomains must list at least one domain.");
        if (string.IsNullOrWhiteSpace(security.AlertEmail) || !security.AlertEmail.Contains('@'))
            errors.Add("Security:AlertEmail must be a valid mailbox.");

        // Background services.
        if (!background.EmailDispatchEnabled) errors.Add("BackgroundServices:EmailDispatchEnabled must be true.");
        if (!background.TemporaryCopyPurgeEnabled) errors.Add("BackgroundServices:TemporaryCopyPurgeEnabled must be true.");
        if (!background.NotificationPurgeEnabled) errors.Add("BackgroundServices:NotificationPurgeEnabled must be true.");
        if (!background.StorageScanEnabled) errors.Add("BackgroundServices:StorageScanEnabled must be true.");
        var antivirus = Bind<AntivirusOptions>(AntivirusOptions.SectionName);
        if (!antivirus.Enabled) errors.Add("Antivirus:Enabled must be true (false is only accepted in Development).");
        else if (antivirus.Engine == AntivirusEngine.CommandLine)
        {
            if (string.IsNullOrWhiteSpace(antivirus.ScannerExecutable)) errors.Add("Antivirus:ScannerExecutable must be set for the CommandLine engine.");
            if (!antivirus.ScannerArguments.Any(a => a.Contains("{file}", StringComparison.Ordinal))) errors.Add("Antivirus:ScannerArguments must contain {file} for the CommandLine engine.");
            if (antivirus.ThreatExitCodes.Length == 0) errors.Add("Antivirus:ThreatExitCodes must list at least one exit code that means 'threat' for the CommandLine engine.");
        }

        if (security.ContentSecurityPolicy == ContentSecurityPolicyMode.Off) errors.Add("Security:ContentSecurityPolicy must be ReportOnly or Enforce (Off is only accepted in Development).");


        // Administrator network restriction (Q11).
        if (security.AdminNetworkRestriction != AdminNetworkRestrictionMode.Enforced)
            errors.Add("Security:AdminNetworkRestriction must be 'Enforced' ('Disabled' is only accepted in Development).");
        else if (security.AdminAllowedNetworks.Length == 0
                 || security.AdminAllowedNetworks.Any(n => !IPNetwork.TryParse(n, out _)))
            errors.Add("Security:AdminAllowedNetworks must be a non-empty list of valid CIDR networks.");
        else
        {
            // Without a second factor the network restriction is the main barrier: it must name an administration network,
            // not "everything" (0.0.0.0/0) nor a whole organisation.
            foreach (var entry in security.AdminAllowedNetworks)
            {
                var cidr = IPNetwork.Parse(entry);
                bool ipv4 = cidr.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
                if (cidr.PrefixLength < (ipv4 ? MinAdminNetworkPrefixIpv4 : MinAdminNetworkPrefixIpv6))
                    errors.Add($"Security:AdminAllowedNetworks entry '{entry}' is too wide: use /{MinAdminNetworkPrefixIpv4} or narrower " +
                               $"for IPv4, /{MinAdminNetworkPrefixIpv6} or narrower for IPv6.");
            }
        }

        // Proxy topology.
        if (network.ProxyMode is null)
            errors.Add("Network:ProxyMode must be set to 'Direct' or 'Proxied'.");
        else if (network.ProxyMode == ProxyMode.Proxied
                 && (network.KnownProxies.Length == 0 || network.KnownProxies.Any(p => !IPAddress.TryParse(p, out _))))
            errors.Add("Network:KnownProxies must list valid proxy addresses when ProxyMode is 'Proxied'.");

        return errors;
    }

    /// <summary>Widest accepted administrator network: a /16 in IPv4, a /48 in IPv6.</summary>
    public const int MinAdminNetworkPrefixIpv4 = 16;
    public const int MinAdminNetworkPrefixIpv6 = 48;

    private T Bind<T>(string section) where T : class, new() =>
        configuration.GetSection(section).Get<T>() ?? new T();

    private static void CheckRoot(List<string> errors, string key, string? path, string contentRoot, bool allowUnc)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            errors.Add($"{key} must be set.");
            return;
        }

        if (path.Contains(Placeholder, StringComparison.Ordinal))
            return; // already reported as a placeholder; a marker is not a valid path to analyse

        var isUnc = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (isUnc && !allowUnc)
        {
            errors.Add($"{key} must be a local path, not a network share.");
            return;
        }

        if (!isUnc && !Path.IsPathFullyQualified(path))
        {
            errors.Add($"{key} must be a UNC or absolute path.");
            return;
        }

        if (IsUnder(path, contentRoot))
            errors.Add($"{key} must be outside the application folder (it changes at every deployment).");
    }

    private static void CheckNoOverlap(List<string> errors, params (string Key, string? Path)[] roots)
    {
        var configured = roots.Where(r => !string.IsNullOrWhiteSpace(r.Path) && !r.Path.Contains(Placeholder, StringComparison.Ordinal)).ToArray();
        for (var i = 0; i < configured.Length; i++)
        for (var j = i + 1; j < configured.Length; j++)
        {
            if (IsUnder(configured[i].Path!, configured[j].Path!) || IsUnder(configured[j].Path!, configured[i].Path!))
                errors.Add($"{configured[i].Key} and {configured[j].Key} must be distinct and must not overlap.");
        }
    }

    private static void CheckConnectionString(List<string> errors, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            errors.Add("ConnectionStrings:DefaultConnection must be set.");
            return;
        }

        SqlConnectionStringBuilder builder;
        try { builder = new SqlConnectionStringBuilder(connectionString); }
        catch (ArgumentException)
        {
            errors.Add("ConnectionStrings:DefaultConnection is not a valid SQL Server connection string.");
            return;
        }

        if (builder.DataSource.TrimStart().StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase))
            errors.Add("LocalDB is refused outside Development.");
        if (builder.Encrypt != SqlConnectionEncryptOption.Mandatory && builder.Encrypt != SqlConnectionEncryptOption.Strict)
            errors.Add("The connection string must set Encrypt=True.");
        if (builder.TrustServerCertificate)
            errors.Add("The connection string must not set TrustServerCertificate=True.");
        if (!string.Equals(builder.ApplicationName, SqlApplicationName, StringComparison.Ordinal))
            errors.Add($"The connection string must set Application Name={SqlApplicationName} (it identifies the application in SQL Server).");

        // Every attempt waits up to ConnectTimeout, and the driver waits ConnectRetryInterval between attempts.
        var budget = (builder.ConnectRetryCount + 1) * builder.ConnectTimeout + builder.ConnectRetryCount * builder.ConnectRetryInterval;
        if (builder.ConnectRetryCount < 1 || budget >= MaxConnectionBudgetSeconds)
            errors.Add($"The connection string must retry (ConnectRetryCount >= 1) within less than {MaxConnectionBudgetSeconds} s in total (now {budget} s).");

        // With MARS the provider disables EF savepoints: a failed SaveChanges inside a transaction could no longer be undone cleanly.
        if (builder.MultipleActiveResultSets) errors.Add("The connection string must not enable MultipleActiveResultSets (it disables EF savepoints).");

        if (!builder.IntegratedSecurity || !string.IsNullOrEmpty(builder.UserID) || !string.IsNullOrEmpty(builder.Password))
            errors.Add("The connection string must use Windows authentication (no User ID or Password).");
    }

    private static bool IsLocalServer(string connectionString)
    {
        try
        {
            var dataSource = new SqlConnectionStringBuilder(connectionString).DataSource.Trim();
            foreach (var prefix in new[] { "tcp:", "np:", "lpc:" })
                if (dataSource.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    dataSource = dataSource[prefix.Length..];

            var host = dataSource.Split('\\', ',')[0].Trim();
            return LocalServerNames.Contains(host, StringComparer.OrdinalIgnoreCase)
                   || string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string parent)
    {
        static string Normalize(string value) =>
            Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        return Normalize(path).StartsWith(Normalize(parent), StringComparison.OrdinalIgnoreCase);
    }
}
