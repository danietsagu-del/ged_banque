namespace ged_banque.Options;

public static class OptionsRegistration
{
    /// <summary>Registers every typed option with data-annotation validation checked at startup.</summary>
    public static IServiceCollection AddAppOptions(this IServiceCollection services)
    {
        services.AddValidatedOptions<FileStorageOptions>(FileStorageOptions.SectionName);
        services.AddValidatedOptions<EmailOptions>(EmailOptions.SectionName);
        services.AddValidatedOptions<ArchiveRetrievalOptions>(ArchiveRetrievalOptions.SectionName);
        services.AddValidatedOptions<ImportOptions>(ImportOptions.SectionName);
        services.AddValidatedOptions<AntivirusOptions>(AntivirusOptions.SectionName);
        services.AddValidatedOptions<BackgroundServicesOptions>(BackgroundServicesOptions.SectionName);
        services.AddValidatedOptions<NotificationOptions>(NotificationOptions.SectionName);
        services.AddValidatedOptions<DatabaseOptions>(DatabaseOptions.SectionName);
        services.AddValidatedOptions<SeedOptions>(SeedOptions.SectionName);
        services.AddValidatedOptions<AccountOptions>(AccountOptions.SectionName);
        services.AddValidatedOptions<AnnouncementOptions>(AnnouncementOptions.SectionName);
        services.AddValidatedOptions<SecurityOptions>(SecurityOptions.SectionName);
        services.AddValidatedOptions<NetworkOptions>(NetworkOptions.SectionName);
        services.AddValidatedOptions<AppDataProtectionOptions>(AppDataProtectionOptions.SectionName);
        services.AddValidatedOptions<RateLimitingOptions>(RateLimitingOptions.SectionName);
        services.AddValidatedOptions<AuditOptions>(AuditOptions.SectionName);
        services.AddValidatedOptions<LoggingOptions>(LoggingOptions.SectionName);

        services.AddSingleton<IStartupConfigurationValidator, StartupConfigurationValidator>();
        return services;
    }

    private static void AddValidatedOptions<TOptions>(this IServiceCollection services, string section)
        where TOptions : class
    {
        services.AddOptions<TOptions>()
            .BindConfiguration(section)
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}
