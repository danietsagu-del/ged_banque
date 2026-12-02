using System.Text.Json;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Cli;

/// <summary>
/// The commands that follow a database RESTORE (plan item 3.9). They run in the minimal host, under the operator's
/// Windows account, and are audited. The site stays closed (app_offline.htm) until the checklist of docs/deploiement.md is done.
/// </summary>
public static class RestoreCommands
{
    /// <summary>The actor of the audit line written by scripts/load-users.sql (kept equal to the script by a test).</summary>
    public const string SqlLoadActor = "Chargement SQL initial";

    public const string CheckAuditMirror = "--check-audit-mirror";
    public const string InvalidateAdminCredentials = "--invalidate-admin-credentials";
    public const string RotateStamps = "--rotate-stamps";

    private const string AdministratorIds =
        "SELECT ur.[UserId] FROM [AspNetUserRoles] ur JOIN [AspNetRoles] r ON r.[Id] = ur.[RoleId] WHERE r.[Name] = 'AdministrateurIT'";

    private const string ClearSetupLinks =
        "[SetupLinkTokenHash] = NULL, [SetupLinkExpiresAt] = NULL, [SetupLinkIssuedAt] = NULL, [SetupLinkUsedAt] = NULL";

    public static bool IsRestoreCommand(string[] args) =>
        args.Contains(CheckAuditMirror, StringComparer.Ordinal)
        || args.Contains(InvalidateAdminCredentials, StringComparer.Ordinal)
        || args.Contains(RotateStamps, StringComparer.Ordinal);

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter output)
    {
        var db = services.GetRequiredService<ApplicationDbContext>();
        var audit = services.GetRequiredService<IAuditService>();
        string actor = $"{Environment.UserDomainName}\\{Environment.UserName}";

        if (args.Contains(RotateStamps, StringComparer.Ordinal))
        {
            // Every session and every password link of every account falls.
            int count = await db.Database.ExecuteSqlRawAsync(
                $"UPDATE [AspNetUsers] SET [SecurityStamp] = CONVERT(nvarchar(36), NEWID()), {ClearSetupLinks}");
            await audit.JournaliserTentativeAsync(actor, TypeActionAudit.AccountUpdated,
                $"Restauration : security stamp de {count} compte(s) renouvelé, liens annulés.", ResultatAudit.Succes);
            await output.WriteLineAsync($"{count} compte(s) : sessions et liens invalidés.");
            return AdminExitCode.Success;
        }

        if (args.Contains(InvalidateAdminCredentials, StringComparer.Ordinal))
        {
            // A password stolen after the restore point must not come back with the restored data.
            await db.Database.ExecuteSqlRawAsync(
                $"DELETE FROM [AspNetUserTokens] WHERE [UserId] IN ({AdministratorIds}) AND [Name] IN ('AuthenticatorKey', 'RecoveryCodes')");
            int count = await db.Database.ExecuteSqlRawAsync(
                "UPDATE [AspNetUsers] SET [PasswordHash] = NULL, [TwoFactorEnabled] = 0, [MustChangePassword] = 1, " +
                $"[SecurityStamp] = CONVERT(nvarchar(36), NEWID()), {ClearSetupLinks} WHERE [Id] IN ({AdministratorIds})");
            await audit.JournaliserTentativeAsync(actor, TypeActionAudit.MfaReset,
                $"Restauration : mot de passe et deuxième facteur de {count} administrateur(s) supprimés.", ResultatAudit.Succes);
            await output.WriteLineAsync($"{count} administrateur(s) sans mot de passe ni deuxième facteur : utiliser --reset-admin pour revenir.");
            return AdminExitCode.Success;
        }

        return await CheckAuditMirrorAsync(services, db, audit, actor, output);
    }

    // Does the audit copy outside the database cover the restore point without a gap? The newest mirrored audit row of the
    // RESTORED database must be found in the copy, and every copy file must be readable.
    private static async Task<int> CheckAuditMirrorAsync(
        IServiceProvider services, ApplicationDbContext db, IAuditService audit, string actor, TextWriter output)
    {
        string? folder = services.GetRequiredService<IOptions<AuditOptions>>().Value.MirrorFolder;
        string? problem = null;

        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            problem = "le dossier de la copie d'audit est absent";
        }
        else
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(folder, "audit-*.json"))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        using var json = JsonDocument.Parse(line);
                        if (json.RootElement.TryGetProperty("AuditId", out var id)) ids.Add(id.ToString());
                    }
                    catch (JsonException)
                    {
                        problem = $"le fichier {Path.GetFileName(file)} est tronqué ou corrompu";
                    }
                }
            }

            if (problem is null)
            {
                var recent = await db.AuditLogs.AsNoTracking().OrderByDescending(a => a.DateHeure).Take(500).ToListAsync();
                // The audit line written by scripts/load-users.sql goes straight into the database and has no copy outside it:
                // it is not a gap, so a restore taken right after the first user load must not disable every account.
                var newest = recent.FirstOrDefault(a => AuditMirror.IsMirrored(a.TypeAction) && a.Acteur != SqlLoadActor);
                if (newest is not null && !ids.Contains(newest.Id.ToString()))
                    problem = "le dernier événement audité de la base restaurée est introuvable dans la copie (trou ou fichier manquant)";
            }
        }

        if (problem is null)
        {
            await output.WriteLineAsync("La copie d'audit couvre le point de restauration sans trou apparent.");
            return AdminExitCode.Success;
        }

        // Without a trustworthy copy nobody can tell what happened after the restore point: non-administrators are disabled.
        int disabled = await db.Database.ExecuteSqlRawAsync(
            "UPDATE [AspNetUsers] SET [EstActif] = 0, [SecurityStamp] = CONVERT(nvarchar(36), NEWID()) " +
            $"WHERE [Id] NOT IN ({AdministratorIds})");
        await audit.JournaliserTentativeAsync(actor, TypeActionAudit.AccountDeactivated,
            $"Contrôle de continuité de l'audit en échec ({problem}) : {disabled} compte(s) non administrateur désactivé(s).",
            ResultatAudit.Echec);
        await output.WriteLineAsync($"ÉCHEC : {problem}. {disabled} compte(s) non administrateur désactivé(s) ; revue manuelle nécessaire.");
        return AdminExitCode.AuditGap;
    }
}
