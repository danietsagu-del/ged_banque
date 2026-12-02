using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Options;
using ged_banque.Security;
using ged_banque.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Formatting.Compact;

namespace ged_banque.Cli;

/// <summary>
/// The minimal host of the emergency commands. It is built WITHOUT the web site: no seed, no startup check, no
/// background task, no controller. It reads the same configuration as the site (connection string, key folder) so that
/// a link it issues is accepted by the site, and it runs to completion before any Run().
/// </summary>
public static class AdminHost
{
    public const string EventLogSource = "ged_banque";

    public static IHost Build(string[] args)
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
                          ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                          ?? Environments.Production;

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            EnvironmentName = environment,
            // The scheduled task starts the program from anywhere: the settings live next to the application.
            ContentRootPath = AppContext.BaseDirectory
        });

        var services = builder.Services;
        services.AddAppOptions();
        services.AddSingleton(TimeProvider.System);
        services.AddAppDataProtection(builder.Configuration["DataProtection:KeysPath"], builder.Configuration["DataProtection:ProtectionDescriptor"]);
        services.AddSingleton<IPublicLinkBuilder, PublicLinkBuilder>();

        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

        services.AddIdentityCore<ApplicationUser>(IdentitySetup.Configure)
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders()
            .AddPasswordValidator<LeakedPasswordValidator>()
            .AddPasswordValidator<InitialPasswordValidator>();

        services.AddSingleton<IStockageFichiers, StockageFichiersLocal>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddSingleton<IAuditMirror, AuditMirror>();
        services.AddScoped<IGenerateurMatricule, GenerateurMatricule>();
        services.AddScoped<IFileCourriels, FileCourriels>();
        services.AddScoped<IServiceEmail, ServiceEmailSmtp>();
        services.AddScoped<IPasswordSetupLinkService, PasswordSetupLinkService>();
        services.AddScoped<ILeakedPasswordScanner, LeakedPasswordScanner>();

        ConfigureLogging(builder);
        return builder.Build();
    }

    // Rolling JSON files (shared: the site may write to the same folder) and, on Windows, the Event Log for warnings
    // and above (the source is created by the installation script, never by the program).
    private static void ConfigureLogging(HostApplicationBuilder builder)
    {
        var configured = builder.Configuration["Journalisation:Dossier"];
        var folder = string.IsNullOrWhiteSpace(configured) ? Path.Combine(AppContext.BaseDirectory, "logs") : configured;

        var configuration = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.WithProperty("Command", "admin-cli")
            .WriteTo.File(new CompactJsonFormatter(), Path.Combine(folder, "admin-cli-.json"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30, shared: true);

        if (OperatingSystem.IsWindows())
            configuration.WriteTo.EventLog(EventLogSource, manageEventSource: false,
                restrictedToMinimumLevel: Serilog.Events.LogEventLevel.Warning);

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(configuration.CreateLogger(), dispose: true);
    }
}
