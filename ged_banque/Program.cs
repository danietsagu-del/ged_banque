using ged_banque.Data;
using ged_banque.Models;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ged_banque.Services;
using ged_banque.Services.Compliance;
using ged_banque.Infrastructure;
using ged_banque.Options;
using ged_banque.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;

// One culture for the whole process (web site, background services, emergency commands): what people read never depends on the
// regional settings of the server's account.
AppCulture.Apply();

// Emergency commands (--reset-admin, --scan-leaked-passwords) run with a minimal host, before and instead of the web site.
if (ged_banque.Cli.AdminCommandLine.IsAdminCommand(args))
    return await ged_banque.Cli.AdminCommandLine.RunAsync(args);

// Whatever stops the host from starting is written to a file and to the Event Log before the process ends.
Microsoft.Extensions.Configuration.IConfiguration? startupConfiguration = null;
try
{
    var builder = WebApplication.CreateBuilder(args);
    startupConfiguration = builder.Configuration;

    // Typed options (validated at startup) and the injected clock (TimeProvider) used everywhere.
    builder.Services.AddAppOptions();
    builder.Services.AddSingleton(TimeProvider.System);

    // IIS waits 30 s (web.config shutdownTimeLimit); the application stops its own work within 25 s so it ends cleanly before that.
    builder.Services.Configure<Microsoft.Extensions.Hosting.HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));

    // Technical logs: JSON files, Event Log for errors (see LoggingSetup). The default console/Event Log providers are replaced.
    builder.Logging.ClearProviders();
    builder.Services.AddAppLogging(builder.Environment.IsDevelopment());
    builder.Services.AddSingleton<SchemaState>();
    builder.Services.AddSingleton<SchemaInitializer>();
    builder.Services.AddSingleton<DiskSpace>();
    builder.Services.AddSingleton<ShareUsageCache>();
    builder.Services.AddSingleton<ShareUsageService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ShareUsageService>());
    builder.Services.AddScoped<ReadinessChecks>();
    builder.Services.AddHostedService<SchemaRecoveryService>();
    builder.Services.AddAppDataProtection(builder.Configuration["DataProtection:KeysPath"], builder.Configuration["DataProtection:ProtectionDescriptor"]);
    builder.Services.AddSingleton<IPublicLinkBuilder, PublicLinkBuilder>();
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped<IAccessSubjectLoader, AccessSubjectLoader>();
    builder.Services.AddScoped<ICurrentUser, CurrentUser>();
    builder.Services.AddMemoryCache();
    builder.Services.AddScoped<ILayoutStateProvider, LayoutStateProvider>();
    builder.Services.AddScoped<IDocumentAccessPolicy, DocumentAccessPolicy>();
    builder.Services.AddOptions<SecurityStampValidatorOptions>()
        .Configure<TimeProvider>((options, time) =>
        {
            options.TimeProvider = time;
            options.ValidationInterval = SessionPolicy.StampValidationInterval;
        });

    // Every action requires an authenticated user unless it carries an explicit [AllowAnonymous], and every
    // unsafe request must carry an anti-forgery token (no exception, not even Logout).
    builder.Services.AddAuthorization(options =>
        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    builder.Services.AddControllersWithViews(options =>
    {
        options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
        options.Filters.Add<AntiforgeryFailureFilter>(); // French "session expired" page on a refused token
        options.Filters.Add<AppLockTimeoutFilter>();     // French "operation in progress" page (409), never a 500
        options.Filters.Add<ged_banque.Filters.ForcedPasswordChangeFilter>(); // MustChangePassword (database) blocks every other page
        options.Filters.Add<ged_banque.Filters.MfaEnrollmentFilter>();           // an administrator without a second factor must enrol first
        options.Filters.Add<ged_banque.Filters.ConcurrencyFailureFilter>();     // a lost race on a row: French message, never a 500
    });
    builder.Services.AddAntiforgery(options =>
        CookieHardening.Apply(options.Cookie, builder.Environment.IsDevelopment()));
    builder.Services.AddCookieHardening(builder.Environment.IsDevelopment());

    // Sign-in rate limit, per client IP address (limits come from the RateLimiting options).
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddPolicy("login", context =>
        {
            var limits = context.RequestServices.GetRequiredService<IOptions<RateLimitingOptions>>().Value;
            return RateLimitPartition.GetSlidingWindowLimiter(
                ged_banque.Security.ClientAddress.RateLimitKey(context.Connection.RemoteIpAddress),
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = limits.LoginPermitLimit,
                    Window = TimeSpan.FromMinutes(limits.LoginWindowMinutes),
                    SegmentsPerWindow = 5,
                    QueueLimit = 0
                });
        });
        options.OnRejected = async (context, _) =>
        {
            context.HttpContext.Response.Headers.RetryAfter = "300";
            context.HttpContext.Response.ContentType = "text/html; charset=utf-8";
            await context.HttpContext.Response.WriteAsync(
                "<!doctype html><html lang=\"fr\"><head><meta charset=\"utf-8\"><title>Trop de tentatives</title></head>" +
                "<body><h1>Trop de tentatives</h1><p>Trop de tentatives ont été effectuées depuis votre poste. Réessayez dans quelques minutes.</p></body></html>",
                context.HttpContext.RequestAborted);
        };
    });
    builder.Services.AddScoped<IGenerateurReferenceDocument, GenerateurReferenceDocument>();
    builder.Services.AddScoped<IGenerateurMatricule, GenerateurMatricule>();
    builder.Services.AddScoped<IAuditService, AuditService>();
    builder.Services.AddScoped<IReadAuditRecorder, ReadAuditRecorder>();
    builder.Services.AddScoped<IAnomalyRecorder, AnomalyRecorder>();
    builder.Services.AddSingleton<IAuditMirror, AuditMirror>();
    builder.Services.AddSingleton<LoginFailureAuditService>();
    builder.Services.AddSingleton<ILoginFailureAggregator>(sp => sp.GetRequiredService<LoginFailureAuditService>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<LoginFailureAuditService>());
    builder.Services.AddScoped<IImportDocumentsService, ImportDocumentsService>();
    builder.Services.AddScoped<IArchiveZipService, ArchiveZipService>();
    builder.Services.AddScoped<IRecuperationArchiveService, RecuperationArchiveService>();
    builder.Services.AddScoped<IVersionFileResolver, VersionFileResolver>();
    builder.Services.AddScoped<IStorageConsistencyService, StorageConsistencyService>();
    builder.Services.AddScoped<IServiceEmail, ServiceEmailSmtp>();
    builder.Services.AddScoped<IFileCourriels, FileCourriels>();
    builder.Services.AddScoped<INotificationService, NotificationService>();
    builder.Services.AddScoped<IDocumentListStats, DocumentListStats>();
    builder.Services.AddScoped<IPublicationAnnouncementService, PublicationAnnouncementService>();
    builder.Services.AddScoped<ILeakedPasswordScanner, LeakedPasswordScanner>();
    builder.Services.AddScoped<IPasswordSetupLinkService, PasswordSetupLinkService>();
    builder.Services.AddScoped<IInitialPasswordSignIn, InitialPasswordSignIn>();
    builder.Services.AddScoped<IAccessRequestLifecycle, AccessRequestLifecycle>();
    builder.Services.AddScoped<FileTransaction>();
    builder.Services.AddScoped<IUploadGate, UploadGate>();
    builder.Services.AddScoped<IAccessRequestReport, AccessRequestReport>();
    builder.Services.AddScoped<IAuditSummaryReport, AuditSummaryReport>();
    builder.Services.AddScoped<IComplianceReportRecorder, ComplianceReportRecorder>();
    // Antivirus on (production) or off (Development): the switch is the Antivirus:Enabled option.
    builder.Services.AddScoped<IAntivirusScanner>(sp => sp.GetRequiredService<IOptions<AntivirusOptions>>().Value switch
    {
        { Enabled: false } => new DisabledAntivirusScanner(),
        { Engine: AntivirusEngine.OnAccess } => ActivatorUtilities.CreateInstance<OnAccessAntivirusScanner>(sp),
        { Engine: AntivirusEngine.CommandLine } => ActivatorUtilities.CreateInstance<CommandLineAntivirusScanner>(sp),
        _ => ActivatorUtilities.CreateInstance<DefenderAntivirusScanner>(sp)
    });
    builder.Services.AddSingleton<IAdminNetworkPolicy, AdminNetworkPolicy>();
    builder.Services.AddSingleton<IAdminLoginLimiter, AdminLoginLimiter>();
    builder.Services.AddScoped<ged_banque.Security.IAdminAlarm, ged_banque.Security.AdminAlarm>();
    builder.Services.AddHostedService<ExpeditionCourrielsService>();
    builder.Services.AddHostedService<NettoyageCopiesTemporairesService>();
    builder.Services.AddHostedService<NotificationCleanupService>();
    builder.Services.AddAntivirusSelfTest();
    builder.Services.AddHostedService<StorageScanService>();
    builder.Services.AddSingleton<IStockageFichiers, StockageFichiersLocal>();

    //  taille max d'upload 
    builder.Services.Configure<FormOptions>(options =>
    {
        options.MultipartBodyLengthLimit = 100 * 1024 * 1024; // 100 Mo
    });

    // --- Base de données ---

    builder.Services.AddDbContext<ApplicationDbContext>(options =>
        options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));


    builder.Services.AddIdentity<ApplicationUser, IdentityRole>(IdentitySetup.Configure)
    .AddPasswordValidator<LeakedPasswordValidator>()
    .AddPasswordValidator<InitialPasswordValidator>()
    .AddSignInManager<AppSignInManager>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();


    builder.Services.ConfigureApplicationCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        SessionPolicy.Configure(options);
    });

    var app = builder.Build();

    // Behind a reverse proxy the client address comes from the forwarded headers, and ONLY from the declared proxies.
    var networkOptions = app.Services.GetRequiredService<IOptions<NetworkOptions>>().Value;
    if (networkOptions.ProxyMode == ProxyMode.Proxied)
    {
        var forwarded = new ForwardedHeadersOptions
        {
            ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        };
        forwarded.KnownProxies.Clear();
        foreach (var proxy in networkOptions.KnownProxies)
            forwarded.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
        app.UseForwardedHeaders(forwarded);
    }

    // Refuse to start on an incomplete or weakening configuration (see StartupConfigurationValidator).
    var configurationErrors = app.Services.GetRequiredService<IStartupConfigurationValidator>().Validate();
    if (configurationErrors.Count > 0)
    {
        foreach (var error in configurationErrors)
            app.Logger.LogCritical("Invalid configuration: {Error}", error);
        throw new InvalidOperationException("Invalid configuration, startup refused: " + string.Join(" | ", configurationErrors));
    }

    // The second factor is optional now: say it at every start, so that the choice stays visible in the technical log.
    if (!app.Environment.IsDevelopment() && !app.Services.GetRequiredService<IOptions<SecurityOptions>>().Value.AdminMfaRequired)
        app.Logger.LogWarning("The second factor is not required for administrators (Security:AdminMfaRequired=false): " +
                              "the administrator network restriction and the per-account limiter are the only barriers.");

    app.UseMiddleware<SecurityHeadersMiddleware>(); // first: even the 503 page and the errors carry the headers

    // A third-party antivirus is only trusted once it has been seen blocking the EICAR test file on the scanning folder.
    var antivirusOptions = app.Services.GetRequiredService<IOptions<AntivirusOptions>>().Value;
    if (antivirusOptions.Enabled && antivirusOptions.Engine == AntivirusEngine.OnAccess && antivirusOptions.SelfTestAtStartup)
        await AntivirusSelfTest.RunAsync(new OnAccessAntivirusScanner(app.Services.GetRequiredService<ILogger<OnAccessAntivirusScanner>>()),
            app.Logger, Path.GetTempPath());

    // While the schema is incomplete (pending migrations that may not be applied here), nothing is served except
    // the health endpoints: no page runs on an incomplete schema or without the startup checks.
    app.Use(async (context, next) =>
    {
        if (context.RequestServices.GetRequiredService<SchemaState>().IsReady
            || context.Request.Path.StartsWithSegments("/sante"))
        {
            await next();
            return;
        }

        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = "60";
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.WriteAsync(
            "<!doctype html><html lang=\"fr\"><head><meta charset=\"utf-8\"><title>Service indisponible</title></head>" +
            "<body><h1>Service momentanément indisponible</h1>" +
            "<p>L'application est en cours de mise à jour. Veuillez réessayer dans quelques minutes.</p></body></html>");
    });

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Home/Error");
        if (app.Services.GetRequiredService<IOptions<SecurityOptions>>().Value.HstsEnabled) app.UseHsts(); // see SecurityOptions.HstsEnabled
    }

    // Pages d'erreur conviviales (FR) pour les codes de statut (404 référence introuvable, 403 accès refusé, etc.).
    app.UseStatusCodePagesWithReExecute("/Home/CodeStatut", "?code={0}");

    app.UseHttpsRedirection();
    app.UseAppStaticFiles(); // wwwroot, with the type of the .mjs modules pinned (StaticFilesSetup)
    Serilog.SerilogApplicationBuilderExtensions.UseSerilogRequestLogging(app, options => options.Logger = app.Services.GetRequiredService<Serilog.ILogger>()); // path only, never the query string
    app.UseRouting();
    app.UseRateLimiter();

    app.UseAuthentication();
    app.UseMiddleware<ged_banque.Security.AdminNetworkEnforcementMiddleware>(); // Q11 on every request, not only at sign-in
    app.UseMiddleware<RequestTooLargeMiddleware>(); // endpoints are known here: a body over the limit is refused before it is read

    // Nothing an authenticated user sees may be kept by the browser or a proxy.
    app.Use(async (context, next) =>
    {
        context.Response.Headers.XContentTypeOptions = "nosniff"; // a served file is never re-interpreted by the browser
        if (context.User.Identity?.IsAuthenticated == true)
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Pragma = "no-cache";
                return Task.CompletedTask;
            });
        await next();
    });
    app.UseAuthorization();

    // La racine "/" redirige vers la page de connexion.

    app.MapGet("/", () => Results.Redirect("/Account/Login")).AllowAnonymous();
    app.MapHealthEndpoints();
    app.MapCspReport();


    app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}");


    await app.Services.GetRequiredService<SchemaInitializer>().TryInitializeAsync();

    app.Run();
}
catch (Exception ex) when (ex is not Microsoft.Extensions.Hosting.HostAbortedException)
{
    ged_banque.Infrastructure.StartupLog.Fatal(ex, startupConfiguration?["Journalisation:Dossier"],
        !string.Equals(startupConfiguration?["Journalisation:EventLog"], "false", StringComparison.OrdinalIgnoreCase));
    throw;
}
return 0;

// Exposé pour WebApplicationFactory<Program> dans le projet de tests.
public partial class Program { }
