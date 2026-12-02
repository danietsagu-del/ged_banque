using ged_banque.Options;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The shipped appsettings bind to the typed options, with the same defaults as before.</summary>
public sealed class OptionsBindingTests
{
    private static ServiceProvider Build(params KeyValuePair<string, string?>[] overrides)
    {
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(RepositoryPaths.AppProject, "appsettings.json"), optional: false)
            .AddInMemoryCollection(overrides)
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment());
        services.AddAppOptions();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Existing_french_configuration_keys_bind_to_english_properties()
    {
        using var provider = Build();

        var storage = provider.GetRequiredService<IOptions<FileStorageOptions>>().Value;
        Assert.Equal(85, storage.WarningThresholdPercent);
        Assert.Equal(95, storage.CriticalThresholdPercent);
        Assert.Null(storage.MaxCapacityBytes); // "" in appsettings.json: capacity is measured on the volume

        var email = provider.GetRequiredService<IOptions<EmailOptions>>().Value;
        Assert.False(email.Active);
        Assert.Equal(60, email.DispatchIntervalSeconds);
        Assert.Equal(8, email.MaxAttempts);
        Assert.Equal("ged@banque.cm", email.SenderAddress);

        var archives = provider.GetRequiredService<IOptions<ArchiveRetrievalOptions>>().Value;
        Assert.Equal(24, archives.AccessDurationHours);
        Assert.Equal(30, archives.CleanupIntervalMinutes);
    }

    [Fact]
    public void The_second_factor_is_required_from_nobody_by_default()
    {
        using var provider = Build();
        var security = provider.GetRequiredService<IOptions<SecurityOptions>>().Value;
        Assert.False(security.AdminMfaRequired);
        Assert.False(security.HumanResourcesMfaRequired);

        // The switches still work: true makes the enrolment mandatory again.
        using var required = Build(new("Security:AdminMfaRequired", "true"), new("Security:HumanResourcesMfaRequired", "true"));
        var switched = required.GetRequiredService<IOptions<SecurityOptions>>().Value;
        Assert.True(switched.AdminMfaRequired);
        Assert.True(switched.HumanResourcesMfaRequired);
    }

    [Fact]
    public void Configuration_keys_are_really_read_not_just_defaulted()
    {
        using var provider = Build(
            new("StockageFichiers:CheminRacine", @"\\srv\partage"),
            new("StockageFichiers:SeuilAlerteCritiquePourcent", "90"),
            new("Email:MaxTentatives", "7"),
            new("RecuperationArchive:DureeAccesHeures", "48"),
            new("ImportationHistorique:CheminRacineFichiers", @"\\srv\archives"));

        Assert.Equal(@"\\srv\partage", provider.GetRequiredService<IOptions<FileStorageOptions>>().Value.RootPath);
        Assert.Equal(90, provider.GetRequiredService<IOptions<FileStorageOptions>>().Value.CriticalThresholdPercent);
        Assert.Equal(7, provider.GetRequiredService<IOptions<EmailOptions>>().Value.MaxAttempts);
        Assert.Equal(48, provider.GetRequiredService<IOptions<ArchiveRetrievalOptions>>().Value.AccessDurationHours);
        Assert.Equal(@"\\srv\archives", provider.GetRequiredService<IOptions<ImportOptions>>().Value.FilesRootPath);
    }

    [Fact]
    public void Background_services_and_migrations_default_to_the_current_behaviour()
    {
        using var provider = Build();

        var background = provider.GetRequiredService<IOptions<BackgroundServicesOptions>>().Value;
        Assert.True(background.EmailDispatchEnabled);
        Assert.True(background.TemporaryCopyPurgeEnabled);
        Assert.True(provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ApplyMigrationsOnStartup);
    }

    [Theory]
    [InlineData("Email:Port", "0")]
    [InlineData("Email:MaxTentatives", "0")]
    [InlineData("RecuperationArchive:DureeAccesHeures", "0")]
    [InlineData("StockageFichiers:SeuilAlerteCritiquePourcent", "150")]
    public void Invalid_values_are_rejected_by_data_annotations(string key, string value)
    {
        using var provider = Build(new KeyValuePair<string, string?>(key, value));

        Assert.Throws<OptionsValidationException>(() =>
        {
            provider.GetRequiredService<IOptions<EmailOptions>>().Value.ToString();
            provider.GetRequiredService<IOptions<ArchiveRetrievalOptions>>().Value.ToString();
            provider.GetRequiredService<IOptions<FileStorageOptions>>().Value.ToString();
        });
    }
}
