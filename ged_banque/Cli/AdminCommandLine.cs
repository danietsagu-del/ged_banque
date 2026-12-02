using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Security;
using ged_banque.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Cli;

/// <summary>Exit codes of the emergency commands (the scheduled task and the runbook rely on them).</summary>
public static class AdminExitCode
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int AccountNotFound = 3;
    public const int NotAnAdministrator = 4;
    public const int AuditGap = 5;
}

/// <summary>
/// <c>--reset-admin &lt;email&gt; [--print-link] [--restore-admin-role]</c> gives an administrator a way back in.
/// <c>--scan-leaked-passwords</c> removes the leaked password from every account (run once, outside opening hours).
/// <c>--hash-password</c> prints the hash of the default password of the first user load (see <see cref="HashPasswordCommand"/>).
/// <c>--requeue-failed-emails</c> puts back in the queue the notifications that failed for good (see <see cref="RequeueFailedEmailsCommand"/>).
/// </summary>
public static class AdminCommandLine
{
    public const string ResetAdmin = "--reset-admin";
    public const string ScanLeakedPasswords = "--scan-leaked-passwords";
    public const string PrintLinkFlag = "--print-link";
    public const string RestoreAdminRoleFlag = "--restore-admin-role";

    private const string LockName = "admin-set";

    public static bool IsAdminCommand(string[] args) =>
        args.Contains(ResetAdmin, StringComparer.Ordinal) || args.Contains(ScanLeakedPasswords, StringComparer.Ordinal)
        || RestoreCommands.IsRestoreCommand(args)
        || args.Contains(FillHashesCommand.Name, StringComparer.Ordinal)
        || args.Contains(MigratePathsCommand.Name, StringComparer.Ordinal)
        || args.Contains(HashPasswordCommand.Name, StringComparer.Ordinal)
        || args.Contains(RequeueFailedEmailsCommand.Name, StringComparer.Ordinal);

    public static async Task<int> RunAsync(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        output ??= Console.Out;
        error ??= Console.Error;

        try
        {
            using var host = AdminHost.Build(args);
            await host.StartAsync(); // runs the validation of the typed options, refuses an incomplete configuration

            try
            {
                using var scope = host.Services.CreateScope();
                if (args.Contains(HashPasswordCommand.Name, StringComparer.Ordinal))
                    return await HashPasswordCommand.RunAsync(scope.ServiceProvider, output, error);

                if (args.Contains(RequeueFailedEmailsCommand.Name, StringComparer.Ordinal))
                    return await RequeueFailedEmailsCommand.RunAsync(scope.ServiceProvider, args, output);

                if (args.Contains(MigratePathsCommand.Name, StringComparer.Ordinal))
                    return await MigratePathsCommand.RunAsync(scope.ServiceProvider, args, output);

                if (args.Contains(FillHashesCommand.Name, StringComparer.Ordinal))
                    return await FillHashesCommand.RunAsync(scope.ServiceProvider, args, output);

                if (RestoreCommands.IsRestoreCommand(args))
                    return await RestoreCommands.RunAsync(scope.ServiceProvider, args, output);

                return args.Contains(ScanLeakedPasswords, StringComparer.Ordinal)
                    ? await ScanAsync(scope.ServiceProvider, output)
                    : await ResetAdminAsync(scope.ServiceProvider, args, output, error);
            }
            finally
            {
                await host.StopAsync();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The message goes to the operator's console; the details go to the log files (never a password or a link).
            await error.WriteLineAsync($"Échec de la commande : {ex.GetType().Name}. Consultez le journal technique.");
            Serilog.Log.Logger.Error(ex, "Emergency command failed.");
            return AdminExitCode.Failure;
        }
    }

    private static async Task<int> ScanAsync(IServiceProvider services, TextWriter output)
    {
        int count = await services.GetRequiredService<ILeakedPasswordScanner>().NeutralizeAllAccountsAsync();
        await output.WriteLineAsync($"Analyse terminée : {count} compte(s) ont perdu le mot de passe divulgué.");
        return AdminExitCode.Success;
    }

    private static async Task<int> ResetAdminAsync(IServiceProvider services, string[] args, TextWriter output, TextWriter error)
    {
        var position = Array.IndexOf(args, ResetAdmin);
        var email = position + 1 < args.Length ? args[position + 1] : null;
        if (string.IsNullOrWhiteSpace(email) || email.StartsWith("--", StringComparison.Ordinal))
        {
            await error.WriteLineAsync($"Usage : {ResetAdmin} <e-mail> [{PrintLinkFlag}] [{RestoreAdminRoleFlag}]");
            return AdminExitCode.Usage;
        }

        bool printLink = args.Contains(PrintLinkFlag, StringComparer.Ordinal);
        bool restoreRole = args.Contains(RestoreAdminRoleFlag, StringComparer.Ordinal);

        var db = services.GetRequiredService<ApplicationDbContext>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var audit = services.GetRequiredService<IAuditService>();
        var links = services.GetRequiredService<IPasswordSetupLinkService>();
        var seed = services.GetRequiredService<IOptions<SeedOptions>>().Value;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("ged_banque.AdminCommand");
        var windowsUser = $"{Environment.UserDomainName}\\{Environment.UserName}";

        ApplicationUser user;
        IssuedLink link;

        // Everything that changes the administrator set happens under one application lock and one transaction:
        // all of it, or none of it.
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await SqlAppLock.AcquireAsync(db, LockName);

            var found = await users.FindByEmailAsync(email.Trim());
            if (found is null)
            {
                await error.WriteLineAsync("Aucun compte ne correspond à cette adresse.");
                return AdminExitCode.AccountNotFound;
            }

            user = found;
            bool isAdministrator = await users.IsInRoleAsync(user, RoleNames.AdministrateurIT);
            if (!isAdministrator && !restoreRole)
            {
                await error.WriteLineAsync(
                    $"Ce compte n'est pas administrateur : rien n'a été modifié. Utilisez {RestoreAdminRoleFlag} pour lui rendre le rôle.");
                return AdminExitCode.NotAnAdministrator;
            }

            if (!isAdministrator)
            {
                Require(await users.AddToRoleAsync(user, RoleNames.AdministrateurIT));
                await audit.JournaliserTentativeAsync(windowsUser, TypeActionAudit.AccountUpdated,
                    $"Rôle AdministrateurIT restauré par la commande de secours pour « {user.Email} ».");
            }

            user.EstActif = true;
            Require(await users.SetLockoutEndDateAsync(user, null));
            Require(await users.ResetAccessFailedCountAsync(user));
            if (await users.HasPasswordAsync(user)) Require(await users.RemovePasswordAsync(user));
            Require(await users.ResetAuthenticatorKeyAsync(user));
            Require(await users.SetTwoFactorEnabledAsync(user, false));
            Require(await users.UpdateSecurityStampAsync(user)); // every session of the account falls
            user.MustChangePassword = true;
            Require(await users.UpdateAsync(user));

            if (!await db.Employes.AnyAsync(e => e.UtilisateurId == user.Id))
            {
                var direction = await db.Directions.FirstOrDefaultAsync(d => d.Code == seed.AdminDirectionCode);
                if (direction is null)
                {
                    await error.WriteLineAsync($"La direction « {seed.AdminDirectionCode} » (Seed:AdminDirectionCode) n'existe pas : rien n'a été modifié.");
                    return AdminExitCode.Failure;
                }

                db.Employes.Add(new Employe
                {
                    Matricule = await services.GetRequiredService<IGenerateurMatricule>().GenererAsync(),
                    Nom = "Administrateur", Prenom = "Système", UtilisateurId = user.Id, DirectionId = direction.Id
                });
                await db.SaveChangesAsync();
            }

            // One link per run: a one-hour link shown here, or a 24-hour link sent by e-mail. Never a password.
            link = printLink
                ? await links.IssueAsync(user, SetupLinkChannel.Screen)
                : await links.SendByEmailAsync(user);

            await audit.JournaliserTentativeAsync(windowsUser, TypeActionAudit.BreakGlassUsed,
                $"Commande de secours utilisée pour « {user.Email} » ({(printLink ? "lien affiché" : "lien envoyé par e-mail")}).",
                ResultatAudit.Succes);

            await transaction.CommitAsync();
        }

        // The link is printed ONLY now that everything is committed, and it never goes to a log.
        if (printLink)
        {
            await output.WriteLineAsync($"Lien valable jusqu'au {link.ExpiresAt:dd/MM/yyyy HH:mm} (usage unique) :");
            await output.WriteLineAsync(link.Url);
            await QueueInformationAsync(services, user);
        }
        else
        {
            await output.WriteLineAsync($"Un lien de 24 heures a été envoyé par e-mail à {user.Email}.");
        }

        // Alarm: the other administrators and the security mailbox learn that the emergency way was used.
        logger.LogWarning("BreakGlassUsed: the emergency command reset the administrator account {UserId} (run by {WindowsUser}).",
            user.Id, windowsUser);
        await AlertAsync(services, user, windowsUser, logger);

        return AdminExitCode.Success;
    }

    private static void Require(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException("Identity refused a step: " + string.Join(", ", result.Errors.Select(e => e.Code)));
    }

    // An information e-mail to the account owner, WITHOUT the link (the link was shown on the console).
    private static async Task QueueInformationAsync(IServiceProvider services, ApplicationUser user)
    {
        if (string.IsNullOrWhiteSpace(user.Email)) return;

        await services.GetRequiredService<IFileCourriels>().EnfilerAsync(user.Email, "[GED] Accès de secours utilisé sur votre compte",
            "Bonjour,\n\nLa procédure d'accès de secours a été utilisée sur votre compte. Un lien de définition de mot de passe " +
            "a été remis à l'opérateur. Si vous n'attendiez pas cette opération, prévenez immédiatement la sécurité.");
    }

    private static async Task AlertAsync(IServiceProvider services, ApplicationUser reset, string windowsUser, ILogger logger)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var queue = services.GetRequiredService<IFileCourriels>();
        var smtp = services.GetRequiredService<IServiceEmail>();
        var security = services.GetRequiredService<IOptions<SecurityOptions>>().Value;

        var recipients = (await users.GetUsersInRoleAsync(RoleNames.AdministrateurIT))
            .Where(u => u.EstActif && u.Id != reset.Id).Select(u => u.Email)
            .Append(security.AlertEmail)
            .Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        string subject = "[GED] ALERTE : accès de secours administrateur utilisé";
        string body =
            $"La commande de secours a été exécutée par {windowsUser} sur le compte administrateur « {reset.Email} » " +
            $"le {services.GetRequiredService<TimeProvider>().GetLocalNow():dd/MM/yyyy à HH:mm}. Son mot de passe et son authentificateur ont été réinitialisés. " +
            "Si cette opération n'est pas attendue, contactez immédiatement la sécurité.";

        foreach (var recipient in recipients)
        {
            // Queued for the site to send, AND tried directly once (30 s): the site may be the very thing that is down.
            try { await queue.EnfilerAsync(recipient, subject, body); }
            catch (Exception ex) { logger.LogError(ex, "The alert e-mail could not be queued."); }

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var failure = await smtp.EnvoyerAsync(recipient, subject, body, timeout.Token);
                if (failure is not null) logger.LogWarning("The direct alert e-mail failed: {Reason}", failure);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The direct alert e-mail could not be sent.");
            }
        }
    }
}
