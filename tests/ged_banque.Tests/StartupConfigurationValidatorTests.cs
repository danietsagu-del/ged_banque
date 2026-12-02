using ged_banque.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ged_banque.Tests;

/// <summary>One test per production rule: each mutation of a valid configuration must be refused.</summary>
public sealed class StartupConfigurationValidatorTests
{
    private const string ContentRoot = @"C:\inetpub\ged_banque\releases\1";

    private static Dictionary<string, string?> ValidProductionConfiguration() => new()
    {
        ["ConnectionStrings:DefaultConnection"] =
            "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Application Name=ged_banque;Connect Timeout=15;ConnectRetryCount=3;ConnectRetryInterval=10",
        ["StockageFichiers:CheminRacine"] = @"\\fileserver\ged_partage",
        ["ImportationHistorique:CheminRacineFichiers"] = @"\\fileserver\ged_archives",
        ["DataProtection:KeysPath"] = @"D:\GedBanque\keys",
        ["Audit:MirrorFolder"] = @"E:\GedBanque\audit",
        ["AllowedHosts"] = "ged.banque.local;localhost",
        ["Database:ApplyMigrationsOnStartup"] = "false",
        ["Email:Actif"] = "true",
        ["Email:Hote"] = "smtp.banque.local",
        ["Email:PublicBaseUrl"] = "https://ged.banque.local",
        ["Account:AllowedEmailDomains:0"] = "africagoldenbank.com",
        ["Security:AlertEmail"] = "securite@africagoldenbank.com",
        ["Antivirus:Enabled"] = "true",
        ["DataProtection:ProtectionDescriptor"] = "LOCAL=user",
        ["Security:AdminNetworkRestriction"] = "Enforced",
        ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16",
        ["Network:ProxyMode"] = "Direct"
    };

    private static IReadOnlyList<string> Validate(Dictionary<string, string?> values, string environment = "Production")
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new StartupConfigurationValidator(configuration, new TestEnvironment(environment, ContentRoot)).Validate();
    }

    [Fact]
    public void A_complete_production_configuration_is_accepted()
    {
        Assert.Empty(Validate(ValidProductionConfiguration()));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void The_second_factor_switches_are_never_a_production_start_up_condition(string value)
    {
        var configuration = ValidProductionConfiguration();
        configuration["Security:AdminMfaRequired"] = value;
        configuration["Security:HumanResourcesMfaRequired"] = value;
        Assert.Empty(Validate(configuration));
    }

    public static TheoryData<string, string, string?, string> RefusedProductionSettings => new()
    {
        // description, key, new value (null removes the key), expected error fragment
        { "storage root missing", "StockageFichiers:CheminRacine", null, "StockageFichiers:CheminRacine must be set" },
        { "storage root relative", "StockageFichiers:CheminRacine", @"ged\stockage", "UNC or absolute" },
        { "storage root inside the application", "StockageFichiers:CheminRacine", ContentRoot + @"\stockage", "outside the application folder" },
        { "import root missing", "ImportationHistorique:CheminRacineFichiers", null, "ImportationHistorique:CheminRacineFichiers must be set" },
        { "import root inside the application", "ImportationHistorique:CheminRacineFichiers", ContentRoot + @"\ImportTest", "outside the application folder" },
        { "import root overlaps storage", "ImportationHistorique:CheminRacineFichiers", @"\\fileserver\ged_partage\import", "must not overlap" },
        { "key folder missing", "DataProtection:KeysPath", null, "DataProtection:KeysPath must be set" },
        { "key folder on a network share", "DataProtection:KeysPath", @"\\fileserver\keys", "local path" },
        { "key folder inside the application", "DataProtection:KeysPath", ContentRoot + @"\keys", "outside the application folder" },
        { "audit copy folder missing", "Audit:MirrorFolder", null, "Audit:MirrorFolder must be set" },
        { "audit copy folder on a network share", "Audit:MirrorFolder", @"\\fileserver\audit", "local path" },
        { "audit copy folder inside the application", "Audit:MirrorFolder", ContentRoot + @"\audit", "outside the application folder" },
        { "audit copy folder overlaps the key folder", "Audit:MirrorFolder", @"D:\GedBanque\keys\audit", "must not overlap" },
        { "allowed hosts wildcard", "AllowedHosts", "*", "AllowedHosts" },
        { "allowed hosts missing", "AllowedHosts", null, "AllowedHosts" },
        { "LocalDB", "ConnectionStrings:DefaultConnection", @"Server=(localdb)\mssqllocaldb;Database=ged_banque;Integrated Security=True;Encrypt=True", "LocalDB is refused" },
        { "no encryption", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=False", "Encrypt=True" },
        { "trust server certificate", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=True;TrustServerCertificate=True", "TrustServerCertificate" },
        { "SQL authentication", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;User ID=sa;Password=x;Encrypt=True", "Windows authentication" },
        { "SQL application name missing", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=True", "Application Name=ged_banque" },
        { "SQL reconnection never retried", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=True;Application Name=ged_banque;ConnectRetryCount=0", "ConnectRetryCount >= 1" },
        { "SQL reconnection too long", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=True;Application Name=ged_banque;Connect Timeout=30;ConnectRetryCount=3;ConnectRetryInterval=10", "less than 100 s" },
        { "MARS enabled", "ConnectionStrings:DefaultConnection", "Server=sqlprod01;Database=ged_banque;Integrated Security=True;Encrypt=True;Application Name=ged_banque;MultipleActiveResultSets=True", "MultipleActiveResultSets" },
        { "command-line antivirus without a file placeholder", "Antivirus:Engine", "CommandLine", "must contain {file}" },
        { "command-line antivirus without threat codes", "Antivirus:Engine", "CommandLine", "ThreatExitCodes" },
        { "placeholder left in a setting", "Email:Hote", "<A_RENSEIGNER>", "still holds the placeholder" },
        { "content security policy off", "Security:ContentSecurityPolicy", "Off", "Security:ContentSecurityPolicy must be ReportOnly or Enforce" },
        { "migrations applied at startup", "Database:ApplyMigrationsOnStartup", "true", "ApplyMigrationsOnStartup" },
        { "e-mail inactive", "Email:Actif", "false", "Email:Actif must be true" },
        { "SMTP host missing", "Email:Hote", null, "Email:Hote" },
        { "public URL not https", "Email:PublicBaseUrl", "http://ged.banque.local", "PublicBaseUrl" },
        { "public URL missing", "Email:PublicBaseUrl", null, "PublicBaseUrl" },
        { "no allowed e-mail domain", "Account:AllowedEmailDomains:0", null, "AllowedEmailDomains" },
        { "alert mailbox missing", "Security:AlertEmail", null, "Security:AlertEmail" },
        { "e-mail dispatch disabled", "BackgroundServices:EmailDispatchEnabled", "false", "EmailDispatchEnabled" },
        { "storage scan disabled", "BackgroundServices:StorageScanEnabled", "false", "StorageScanEnabled" },
        { "copy purge disabled", "BackgroundServices:TemporaryCopyPurgeEnabled", "false", "TemporaryCopyPurgeEnabled" },
        { "notification purge disabled", "BackgroundServices:NotificationPurgeEnabled", "false", "NotificationPurgeEnabled" },
        { "admin network restriction disabled", "Security:AdminNetworkRestriction", "Disabled", "must be 'Enforced'" },
        { "admin network restriction unset", "Security:AdminNetworkRestriction", null, "must be 'Enforced'" },
        { "admin network list empty", "Security:AdminAllowedNetworks:0", null, "AdminAllowedNetworks" },
        { "admin network list invalid", "Security:AdminAllowedNetworks:0", "not-a-network", "AdminAllowedNetworks" },
        { "admin network is everything", "Security:AdminAllowedNetworks:0", "0.0.0.0/0", "too wide" },
        { "admin network is a /8", "Security:AdminAllowedNetworks:0", "10.0.0.0/8", "too wide" },
        { "admin network is a /15", "Security:AdminAllowedNetworks:0", "10.20.0.0/15", "too wide" },
        { "admin IPv6 network is a /32", "Security:AdminAllowedNetworks:0", "fd00::/32", "too wide" },
        { "proxy mode unset", "Network:ProxyMode", null, "Network:ProxyMode must be set" },
        { "proxied without known proxies", "Network:ProxyMode", "Proxied", "KnownProxies" }
    };

    [Theory]
    [MemberData(nameof(RefusedProductionSettings))]
    public void A_weakening_production_setting_is_refused(string description, string key, string? value, string expected)
    {
        var values = ValidProductionConfiguration();
        if (value is null) values.Remove(key); else values[key] = value;

        var errors = Validate(values);

        Assert.True(errors.Any(e => e.Contains(expected, StringComparison.Ordinal)),
            $"'{description}' was not refused as expected ('{expected}'). Errors: {string.Join(" | ", errors)}");
    }

    [Theory]
    [InlineData("10.20.0.0/16")]
    [InlineData("10.20.30.0/24")]
    [InlineData("192.168.50.7/32")]
    [InlineData("fd00:1234:5678::/48")]
    [InlineData("fd00:1234:5678:9::/64")]
    public void A_narrow_administration_network_is_accepted(string network)
    {
        var values = ValidProductionConfiguration();
        values["Security:AdminAllowedNetworks:0"] = network;

        Assert.Empty(Validate(values));
    }

    [Fact]
    public void One_too_wide_network_among_good_ones_is_refused_and_named()
    {
        var values = ValidProductionConfiguration();
        values["Security:AdminAllowedNetworks:1"] = "172.16.0.0/12";

        var errors = Validate(values);

        Assert.Contains(errors, e => e.Contains("172.16.0.0/12") && e.Contains("too wide"));
        Assert.DoesNotContain(errors, e => e.Contains("10.20.0.0/16"));
    }

    [Fact]
    public void Proxied_mode_with_known_proxies_is_accepted()
    {
        var values = ValidProductionConfiguration();
        values["Network:ProxyMode"] = "Proxied";
        values["Network:KnownProxies:0"] = "10.0.0.5";

        Assert.Empty(Validate(values));
    }

    [Theory]
    [InlineData("Staging")]
    [InlineData("Acceptance")]
    [InlineData("SomethingUnknown")]
    public void Every_environment_other_than_Development_gets_the_production_rules(string environment)
    {
        var values = ValidProductionConfiguration();
        values.Remove("StockageFichiers:CheminRacine");

        Assert.NotEmpty(Validate(values, environment));
    }

    [Fact]
    public void Development_accepts_a_local_database_and_skips_the_production_rules()
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = @"Server=(localdb)\mssqllocaldb;Database=ged_banque;Trusted_Connection=True"
        };

        Assert.Empty(Validate(values, "Development"));
    }

    [Theory]
    [InlineData("Server=sqlprod01;Database=ged_banque;Integrated Security=True")]
    [InlineData("Server=10.20.30.40,1433;Database=ged_banque;Integrated Security=True")]
    public void Development_with_a_remote_database_is_refused(string connectionString)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = connectionString };

        var errors = Validate(values, "Development");

        Assert.Contains(errors, e => e.Contains("neither local nor LocalDB"));
    }

    [Theory]
    [InlineData(@"Server=.\SQLEXPRESS;Database=x;Integrated Security=True")]
    [InlineData("Server=localhost;Database=x;Integrated Security=True")]
    [InlineData("Server=tcp:127.0.0.1,1433;Database=x;Integrated Security=True")]
    public void Development_accepts_local_servers_in_their_usual_forms(string connectionString)
    {
        var values = new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = connectionString };

        Assert.Empty(Validate(values, "Development"));
    }

    private sealed class TestEnvironment(string name, string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ged_banque";
        public string ContentRootPath { get; set; } = contentRoot;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [Fact]
    public void Production_never_seeds_the_example_reference_data()
    {
        var values = ValidProductionConfiguration();
        Assert.Empty(Validate(values)); // the default is false: nothing is seeded

        values["Seed:ReferenceData"] = "true";
        Assert.Contains(Validate(values), e => e.Contains("Seed:ReferenceData must be false", StringComparison.Ordinal));
    }

    [Fact]
    public void While_the_seed_section_is_present_it_names_the_direction_of_the_first_administrator_and_once_removed_nothing_is_asked()
    {
        var values = ValidProductionConfiguration();
        values["Seed:AdminEmail"] = "admin@africagoldenbank.com";
        Assert.Contains(Validate(values), e => e.Contains("Seed:AdminDirectionName", StringComparison.Ordinal));

        values["Seed:AdminDirectionCode"] = "DG";
        values["Seed:AdminDirectionName"] = "Direction Générale";
        Assert.Empty(Validate(values));

        // The section removed after the first start: the site still starts.
        Assert.Empty(Validate(ValidProductionConfiguration()));
    }
}
