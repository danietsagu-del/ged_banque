using ged_banque.Options;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.1: the production template refuses to start until every marked value is provided, and nothing else is missing.</summary>
public sealed class ProductionTemplateTests
{
    private static readonly string TemplatePath = Path.Combine(RepositoryPaths.AppProject, "appsettings.Production.json");

    private static IReadOnlyList<string> Validate(IDictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new StartupConfigurationValidator(configuration, new Environment("Production")).Validate();
    }

    private static Dictionary<string, string?> Template() =>
        new ConfigurationBuilder().AddJsonFile(TemplatePath).Build().AsEnumerable().Where(e => e.Value is not null)
            .ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void The_template_as_delivered_is_refused_and_names_every_value_to_provide()
    {
        var template = Template();
        var errors = Validate(template);

        Assert.Contains(errors, e => e.Contains("Network:ProxyMode must be set")); // a null cannot be a marker: the validator names it
        foreach (var key in template.Where(e => e.Value!.Contains(StartupConfigurationValidator.Placeholder)).Select(e => e.Key))
            Assert.Contains(errors, e => e.StartsWith(key + " still holds", StringComparison.Ordinal));
    }

    [Fact]
    public void The_template_filled_with_real_values_is_accepted_so_no_required_setting_is_missing_from_it()
    {
        var values = Template();
        var real = new Dictionary<string, string>
        {
            ["ConnectionStrings:DefaultConnection"] = values["ConnectionStrings:DefaultConnection"]!.Replace(StartupConfigurationValidator.Placeholder, "sqlprod01"),
            ["AllowedHosts"] = "ged.banque.local",
            ["StockageFichiers:CheminRacine"] = @"\\fileserver\ged_partage",
            ["ImportationHistorique:CheminRacineFichiers"] = @"\\fileserver\ged_archives",
            ["Email:Hote"] = "smtp.banque.local",
            ["Email:PublicBaseUrl"] = "https://ged.banque.local",
            ["Account:AllowedEmailDomains:0"] = "africagoldenbank.com",
            ["Security:AlertEmail"] = "securite@africagoldenbank.com",
            ["Security:AdminAllowedNetworks:0"] = "10.20.0.0/16",
            ["Network:ProxyMode"] = "Direct",
            ["DataProtection:KeysPath"] = @"D:\GedBanque\keys",
            ["DataProtection:ProtectionDescriptor"] = "LOCAL=user",
            ["Audit:MirrorFolder"] = @"E:\GedBanque\audit",
            ["Journalisation:Dossier"] = @"D:\GedBanque\logs",
            ["Seed:AdminEmail"] = "admin@africagoldenbank.com",
            ["Seed:AdminDirectionCode"] = "DG",
            ["Seed:AdminDirectionName"] = "Direction Générale"
        };
        foreach (var (key, value) in real) values[key] = value;

        var errors = Validate(values);
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        Assert.DoesNotContain(values, e => e.Value!.Contains(StartupConfigurationValidator.Placeholder));
    }

    [Fact]
    public void The_template_holds_no_secret()
    {
        var keys = Template().Keys.ToList();

        Assert.DoesNotContain(keys, k => k.Contains("MotDePasse", StringComparison.OrdinalIgnoreCase) || k.Contains("Password", StringComparison.OrdinalIgnoreCase)
                                         || k.EndsWith("Utilisateur", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("TrustServerCertificate", File.ReadAllText(TemplatePath));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "ged_banque";
        public string ContentRootPath { get; set; } = @"C:\inetpub\ged_banque\releases\1";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
