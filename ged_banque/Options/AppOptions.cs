using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Configuration;

namespace ged_banque.Options;

// Typed configuration. Properties are English; existing configuration keys keep their French names
// through [ConfigurationKeyName], so no appsettings file has to change for the existing sections.

/// <summary>File storage (section <c>StockageFichiers</c>).</summary>
public sealed class FileStorageOptions
{
    public const string SectionName = "StockageFichiers";

    /// <summary>Root of the three storage spaces. Empty only tolerated in Development.</summary>
    [ConfigurationKeyName("CheminRacine")]
    public string? RootPath { get; set; }

    /// <summary>Capacity used by the supervision page. Null or 0: measured from the volume.</summary>
    [ConfigurationKeyName("CapaciteMaxOctets")]
    [Range(0, long.MaxValue)]
    public long? MaxCapacityBytes { get; set; }

    [ConfigurationKeyName("SeuilAlerteAvertissementPourcent")]
    [Range(0, 100)]
    public double WarningThresholdPercent { get; set; } = 85;

    [ConfigurationKeyName("SeuilAlerteCritiquePourcent")]
    [Range(0, 100)]
    public double CriticalThresholdPercent { get; set; } = 95;
}

/// <summary>E-mail sending (section <c>Email</c>).</summary>
public sealed class EmailOptions
{
    public const string SectionName = "Email";

    [ConfigurationKeyName("Actif")]
    public bool Active { get; set; }

    [ConfigurationKeyName("Hote")]
    public string? Host { get; set; }

    [Range(1, 65535)]
    public int Port { get; set; } = 25;

    [ConfigurationKeyName("Ssl")]
    public bool UseSsl { get; set; }

    [ConfigurationKeyName("Expediteur")]
    public string SenderAddress { get; set; } = "ged@banque.cm";

    [ConfigurationKeyName("NomExpediteur")]
    public string SenderName { get; set; } = "GED Banque";

    [ConfigurationKeyName("Utilisateur")]
    public string? UserName { get; set; }

    [ConfigurationKeyName("MotDePasse")]
    public string? Password { get; set; }

    [ConfigurationKeyName("IntervalleExpeditionSecondes")]
    [Range(1, 86400)]
    public double DispatchIntervalSeconds { get; set; } = 60;

    [ConfigurationKeyName("MaxTentatives")]
    [Range(1, 100)]
    public int MaxAttempts { get; set; } = 8;

    /// <summary>Messages taken from the queue at once. A full batch is followed at once by the next one (the queue is drained
    /// without waiting for the next interval), so this only bounds how long one reservation holds its rows.</summary>
    [ConfigurationKeyName("TailleLotExpedition")]
    [Range(1, 1000)]
    public int DispatchBatchSize { get; set; } = 50;

    /// <summary>
    /// Finished e-mails (sent or failed for good) that belong to no notification (announcements, alerts) are deleted after this many
    /// months. The e-mails of a notification go with it (see Notifications:ConservationLuesMois).
    /// </summary>
    [ConfigurationKeyName("ConservationTermineesMois")]
    [Range(1, 120)]
    public int FinishedRetentionMonths { get; set; } = 12;

    /// <summary>Public base URL used to build every link sent by e-mail (never the Host header).</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Time allowed for ONE message to be sent; past it the attempt fails and is retried later.</summary>
    [Range(1, 600)]
    public int SendTimeoutSeconds { get; set; } = 30;
}

/// <summary>Temporary copies extracted from archives (section <c>RecuperationArchive</c>).</summary>
public sealed class ArchiveRetrievalOptions
{
    public const string SectionName = "RecuperationArchive";

    [ConfigurationKeyName("DureeAccesHeures")]
    [Range(0.01, 24 * 30)]
    public double AccessDurationHours { get; set; } = 24;

    [ConfigurationKeyName("IntervalleNettoyageMinutes")]
    [Range(0.1, 24 * 60)]
    public double CleanupIntervalMinutes { get; set; } = 30;

    [ConfigurationKeyName("DelaiApresRefusHeures")]
    [Range(0, 24 * 30)]
    public double RefusalCooldownHours { get; set; } = 24;

    [ConfigurationKeyName("MaxDemandesEnAttenteParUtilisateur")]
    [Range(1, 1000)]
    public int MaxPendingRequestsPerUser { get; set; } = 10;

    [ConfigurationKeyName("MaxDemandesParJourParUtilisateur")]
    [Range(1, 10000)]
    public int MaxRequestsPerUserPerDay { get; set; } = 30;
}

/// <summary>Historical import (section <c>ImportationHistorique</c>).</summary>
public sealed class ImportOptions
{
    public const string SectionName = "ImportationHistorique";

    /// <summary>Root of the historical files. Empty only tolerated in Development (ImportTest/fichiers).</summary>
    [ConfigurationKeyName("CheminRacineFichiers")]
    public string? FilesRootPath { get; set; }
}

public enum AntivirusEngine
{
    /// <summary>Microsoft Defender through MpCmdRun.</summary>
    Defender,

    /// <summary>A third-party antivirus with real-time protection (Kaspersky...): the file is read back and the antivirus blocks it. Proved at startup with EICAR.</summary>
    OnAccess,

    /// <summary>An antivirus command line: <see cref="AntivirusOptions.ScannerExecutable"/>, <see cref="AntivirusOptions.ScannerArguments"/> and the exit codes.</summary>
    CommandLine
}

/// <summary>Antivirus scan of uploads (section <c>Antivirus</c>, used from plan item 1.11).</summary>
public sealed class AntivirusOptions
{
    public const string SectionName = "Antivirus";

    public bool Enabled { get; set; }

    public AntivirusEngine Engine { get; set; } = AntivirusEngine.Defender;

    /// <summary>Arguments of the command-line engine; <c>{file}</c> is replaced by the path of the file to scan.</summary>
    public string[] ScannerArguments { get; set; } = [];

    /// <summary>Exit codes of the command-line engine that mean "clean".</summary>
    public int[] CleanExitCodes { get; set; } = [0];

    /// <summary>Exit codes of the command-line engine that mean "threat". An exit code in neither list refuses the upload.</summary>
    public int[] ThreatExitCodes { get; set; } = [];

    /// <summary>On-access engine: prove at startup, with the EICAR test file, that the antivirus really blocks (refuses to start otherwise).</summary>
    public bool SelfTestAtStartup { get; set; } = true;

    /// <summary>
    /// Minutes between two EICAR self-tests of the on-access antivirus while the site runs (AntivirusSelfTestService). A failure
    /// refuses every upload until the next test passes.
    /// </summary>
    [Range(5, 1440)]
    public int SelfTestIntervalMinutes { get; set; } = 60;

    /// <summary>Path of the Defender command line (MpCmdRun.exe).</summary>
    public string ScannerExecutable { get; set; } = @"C:\Program Files\Windows Defender\MpCmdRun.exe";
}

/// <summary>Switches of the hosted services (section <c>BackgroundServices</c>).</summary>
public sealed class BackgroundServicesOptions
{
    public const string SectionName = "BackgroundServices";

    public bool EmailDispatchEnabled { get; set; } = true;

    public bool TemporaryCopyPurgeEnabled { get; set; } = true;

    /// <summary>The nightly coherence scan (read-only), hash sample and temporary sweep.</summary>
    public bool StorageScanEnabled { get; set; } = true;

    /// <summary>The purge of old, already read in-app notifications.</summary>
    public bool NotificationPurgeEnabled { get; set; } = true;
}

/// <summary>In-app notifications (section <c>Notifications</c>).</summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>A notification is deleted this many months after it was READ. An unread one is never deleted.</summary>
    [ConfigurationKeyName("ConservationLuesMois")]
    [Range(1, 120)]
    public int ReadRetentionMonths { get; set; } = 12;

    [ConfigurationKeyName("IntervalleNettoyageHeures")]
    [Range(0.1, 24 * 7)]
    public double CleanupIntervalHours { get; set; } = 12;

    /// <summary>Notifications shown per page of the notification centre.</summary>
    [ConfigurationKeyName("TaillePage")]
    [Range(5, 200)]
    public int PageSize { get; set; } = 50;
}

/// <summary>Database behaviour (section <c>Database</c>).</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>Apply pending migrations at startup. Must be false outside Development.</summary>
    public bool ApplyMigrationsOnStartup { get; set; } = true;
}

/// <summary>Initial administrator (section <c>Seed</c>, used from plan item 1.2).</summary>
public sealed class SeedOptions
{
    public const string SectionName = "Seed";

    public string? AdminEmail { get; set; }

    public string AdminDirectionCode { get; set; } = "AUD";

    /// <summary>
    /// Name of the direction of the initial administrator, used only when no direction has the code <see cref="AdminDirectionCode"/>
    /// (a production start with <see cref="ReferenceData"/> = false): that single direction is created so that the administrator
    /// has one; the administrator then creates every other direction, category and document type from the Paramétrage menu.
    /// </summary>
    public string? AdminDirectionName { get; set; }

    /// <summary>
    /// Seed the example reference data (twelve directions, the "Note de service" and "Procédure" types and their categories) into
    /// an empty database. False by default and in production: the bank's administrator creates its own directions, categories and
    /// types. True in Development and in the tests, which rely on the examples.
    /// </summary>
    public bool ReferenceData { get; set; }
}

/// <summary>Account rules (section <c>Account</c>).</summary>
/// <summary>Limits on the e-mails that announce a publication (section <c>Announcements</c>).</summary>
public sealed class AnnouncementOptions
{
    public const string SectionName = "Announcements";

    /// <summary>
    /// Recipients one person may notify in a day, all their announcements together (checked under a lock per author): this page is
    /// not a mailing tool.
    /// </summary>
    [Range(1, 10000)]
    public int MaxRecipientsPerDay { get; set; } = 200;

    /// <summary>
    /// False (the default): an announcement reaches only addresses of the bank's domains (<c>Account:AllowedEmailDomains</c>).
    /// True: any address (colleagues of other organisations), counted in the audit. A decision of the bank.
    /// </summary>
    public bool AllowExternalRecipients { get; set; }
}

public sealed class AccountOptions
{
    public const string SectionName = "Account";

    /// <summary>E-mail domains accepted when creating or editing an account.</summary>
    public string[] AllowedEmailDomains { get; set; } = [];
}

public enum AdminNetworkRestrictionMode
{
    /// <summary>Administrator logins are only accepted from <see cref="SecurityOptions.AdminAllowedNetworks"/>.</summary>
    Enforced,

    /// <summary>No network restriction. Only accepted in Development.</summary>
    Disabled
}

/// <summary>Security settings (section <c>Security</c>).</summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>Mailbox that receives security alerts (break-glass use, repeated admin lockouts).</summary>
    public string? AlertEmail { get; set; }

    /// <summary>Null means "not set", which is refused outside Development.</summary>
    public AdminNetworkRestrictionMode? AdminNetworkRestriction { get; set; }

    /// <summary>CIDR networks (for example <c>10.20.0.0/16</c>) allowed for administrator logins.</summary>
    public string[] AdminAllowedNetworks { get; set; } = [];

    /// <summary>
    /// Administrators must enrol a second factor before reaching anything else. OFF by default: the second factor is no longer
    /// required. The mechanism (enrolment page, sign-in code, recovery codes, reset) stays available behind this switch.
    /// </summary>
    public bool AdminMfaRequired { get; set; }

    /// <summary>The same switch for the human-resources role (OFF by default).</summary>
    public bool HumanResourcesMfaRequired { get; set; }

    /// <summary>
    /// Password failures on ONE administrator account, from any address, that block that account for an hour (on top of the
    /// per-address limit). Guessing from several workstations of the administration network stops here.
    /// </summary>
    [Range(3, 1000)]
    public int AdminAccountMaxFailuresPerHour { get; set; } = 20;

    /// <summary>
    /// Sends Strict-Transport-Security. Off by default: once a browser has seen it, it refuses the site for a year if the
    /// certificate is not trusted. Switch on only when the internal certificate is trusted on every workstation.
    /// </summary>
    public bool HstsEnabled { get; set; }

    /// <summary>Content-Security-Policy of the HTML pages: ReportOnly first, Enforce once staging shows no violation.</summary>
    public ContentSecurityPolicyMode ContentSecurityPolicy { get; set; } = ContentSecurityPolicyMode.ReportOnly;
}

public enum ContentSecurityPolicyMode
{
    /// <summary>No Content-Security-Policy. Only accepted in Development.</summary>
    Off,

    /// <summary>The policy is sent as Report-Only: violations are reported and logged, nothing is blocked.</summary>
    ReportOnly,

    /// <summary>The policy is enforced by the browser.</summary>
    Enforce
}

public enum ProxyMode
{
    Direct,
    Proxied
}

/// <summary>Network topology (section <c>Network</c>).</summary>
public sealed class NetworkOptions
{
    public const string SectionName = "Network";

    /// <summary>Null means "not set", which is refused outside Development.</summary>
    public ProxyMode? ProxyMode { get; set; }

    /// <summary>Addresses of the reverse proxies whose forwarded headers are trusted.</summary>
    public string[] KnownProxies { get; set; } = [];
}

/// <summary>Rate limiting of the sign-in endpoints (section <c>RateLimiting</c>).</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Attempts allowed per client IP address in one window. Generous: branches share one NAT address.</summary>
    [Range(1, 100000)]
    public int LoginPermitLimit { get; set; } = 60;

    [Range(1, 1440)]
    public int LoginWindowMinutes { get; set; } = 5;
}

/// <summary>Audit trail (section <c>Audit</c>).</summary>
public sealed class AuditOptions
{
    public const string SectionName = "Audit";

    /// <summary>
    /// Local folder of the audit copy kept OUTSIDE the database (one JSON line per important event). It is the source of
    /// the review after a database restore. Empty only tolerated in Development (the copy is then disabled).
    /// </summary>
    public string? MirrorFolder { get; set; }

    /// <summary>Days the daily files of the copy are kept. 0 = never deleted (the safe default).</summary>
    [Range(0, 36500)]
    public int MirrorRetentionDays { get; set; }

    /// <summary>
    /// True (the default): /sante/pret answers "audit" and the Supervision page warns when the application's database account may
    /// UPDATE or DELETE audit rows (scripts/sql-least-privilege.sql not applied). False only in Development and in the test host.
    /// </summary>
    public bool RequireWriteOnly { get; set; } = true;

    /// <summary>Length of the window in which failed sign-ins of unknown accounts are counted before one audit row is written.</summary>
    [Range(1, 1440)]
    public int LoginFailureWindowMinutes { get; set; } = 5;
}

/// <summary>Data Protection key ring (section <c>DataProtection</c>, used from plan item 1.pre).</summary>
public sealed class AppDataProtectionOptions
{
    public const string SectionName = "DataProtection";

    /// <summary>Local absolute folder holding the key ring, outside the application folder and the file share.</summary>
    public string? KeysPath { get; set; }

    /// <summary>DPAPI-NG protection descriptor of the key ring, for example <c>SID=S-1-5-21-...</c> (the AD group allowed to read the keys).</summary>
    public string? ProtectionDescriptor { get; set; }
}

/// <summary>Technical log files (section <c>Journalisation</c>), used by the emergency command.</summary>
public sealed class LoggingOptions
{
    public const string SectionName = "Journalisation";

    /// <summary>Folder of the rolling JSON log files. Empty means a "logs" folder next to the application.</summary>
    [ConfigurationKeyName("Dossier")]
    public string? Folder { get; set; }

    /// <summary>Whether fatal startup errors also go to the Windows Event Log (true; false only in tests).</summary>
    public bool EventLog { get; set; } = true;

    /// <summary>Days the daily JSON log files are kept.</summary>
    [Range(1, 3650)]
    public int RetentionDays { get; set; } = 90;

    /// <summary>A log file reaching this size is closed and a new one started (the oldest are removed by the retention).</summary>
    [Range(1, 10240)]
    public int MaxFileSizeMegabytes { get; set; } = 100;
}
