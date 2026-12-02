using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.Extensions.Options;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace ged_banque.Services;

/// <summary>Bounded audit text: longer values are cut and end with the marker "…".</summary>
public static class AuditText
{
    public const int ActorMaxLength = 256;
    public const int TargetMaxLength = 256;
    public const int DetailsMaxLength = 4000;
    public const string Marker = "…";

    public static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Length <= maxLength ? value : value[..(maxLength - Marker.Length)] + Marker;
    }
}

/// <summary>
/// Runs an audit write so that a failure can never block the operation it describes (sign-in, password setup,
/// MFA): the error goes to the technical log and the operation continues.
/// </summary>
public static class SafeAudit
{
    public static async Task RunAsync(Microsoft.Extensions.Logging.ILogger logger, Func<Task> audit)
    {
        try
        {
            await audit();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An audit write failed; the audited operation continues.");
        }
    }
}

/// <summary>Copy of the important audit events kept outside the database (one JSON line per event).</summary>
public interface IAuditMirror
{
    /// <summary>Writes the event; never throws. <paramref name="persisted"/> tells whether the database row was saved.</summary>
    void Write(AuditLog entry, bool persisted);
}

/// <summary>
/// The audit copy is the source of the review after a database restore (plan 3.9): it records accounts, roles, MFA,
/// links, blocks, archiving, unarchiving, requests, document creation and import, and version publication.
/// Sign-ins, views and downloads stay in the database only.
/// </summary>
public sealed class AuditMirror : IAuditMirror, IDisposable
{
    private static readonly HashSet<TypeActionAudit> Mirrored =
    [
        TypeActionAudit.CreationDocument, TypeActionAudit.PublicationVersion,
        TypeActionAudit.ArchivageDocument, TypeActionAudit.ArchivageMasse, TypeActionAudit.DesarchivageDocument,
        TypeActionAudit.BlocageDocument, TypeActionAudit.DeblocageDocument,
        TypeActionAudit.DemandeAccesSoumise, TypeActionAudit.DemandeAccesAcceptee,
        TypeActionAudit.DemandeAccesRefusee, TypeActionAudit.DemandeAccesRevoquee,
        TypeActionAudit.ImportationDocuments,
        TypeActionAudit.AccountCreated, TypeActionAudit.AccountUpdated, TypeActionAudit.PasswordChanged,
        TypeActionAudit.PasswordResetSent, TypeActionAudit.PasswordResetCompleted,
        TypeActionAudit.AccountDeactivated, TypeActionAudit.AccountReactivated, TypeActionAudit.AccountUnlocked,
        TypeActionAudit.MfaEnrolled, TypeActionAudit.MfaReset, TypeActionAudit.BreakGlassUsed,
        TypeActionAudit.DirectionCreated, TypeActionAudit.DirectionUpdated, TypeActionAudit.DirectionDeleted,
        TypeActionAudit.DocumentTypeCreated, TypeActionAudit.DocumentTypeUpdated, TypeActionAudit.DocumentTypeDeleted,
        TypeActionAudit.CategoryCreated, TypeActionAudit.CategoryUpdated, TypeActionAudit.CategoryDeleted,
        TypeActionAudit.RequestAutoClosed, TypeActionAudit.StorageRepaired, TypeActionAudit.PublicationAnnounced,
        TypeActionAudit.ComplianceReportViewed
    ];

    /// <summary>Whether an action is copied outside the database (used by the post-restore continuity check).</summary>
    internal static bool IsMirrored(TypeActionAudit type) => Mirrored.Contains(type);

    private readonly Logger? _file;
    private readonly Microsoft.Extensions.Logging.ILogger _log;

    public AuditMirror(IOptions<AuditOptions> options, ILogger<AuditMirror> log)
    {
        _log = log;
        var folder = options.Value.MirrorFolder;

        if (string.IsNullOrWhiteSpace(folder))
        {
            log.LogWarning("Audit:MirrorFolder is not set: the audit copy outside the database is DISABLED.");
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
            var retention = options.Value.MirrorRetentionDays;

            _file = new LoggerConfiguration()
                .WriteTo.File(
                    new CompactJsonFormatter(),
                    Path.Combine(folder, "audit-.json"),
                    rollingInterval: RollingInterval.Day,
                    shared: true,                    // the break-glass command and the site may both write
                    retainedFileCountLimit: null,    // never the default of 31 files
                    retainedFileTimeLimit: retention > 0 ? TimeSpan.FromDays(retention) : null)
                .CreateLogger();
        }
        catch (Exception ex)
        {
            log.LogError(ex, "The audit copy folder {Folder} cannot be used: the copy is DISABLED.", folder);
        }
    }

    public void Write(AuditLog entry, bool persisted)
    {
        if (_file is null || !Mirrored.Contains(entry.TypeAction))
            return;

        try
        {
            _file.Write(LogEventLevel.Information,
                "Audit {AuditId} {Type} {Actor} {Target} {DocumentId} {Result} {Persisted} {EventTime} {Details}",
                entry.Id, entry.TypeAction.ToString(), entry.Acteur, entry.Cible, entry.DocumentId,
                entry.Resultat.ToString(), persisted, entry.DateHeure, entry.Details);
        }
        catch (Exception ex)
        {
            // The copy is a safety net: it must never break the audited operation.
            _log.LogError(ex, "The audit copy could not be written.");
        }
    }

    public void Dispose() => _file?.Dispose();
}
