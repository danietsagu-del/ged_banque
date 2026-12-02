using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>
/// The rule that keeps the notification table from growing for ever: a notification READ more than the retention period ago is
/// deleted together with its e-mail row. An unread notification is never deleted, and neither is one whose e-mail is still
/// waiting to be sent or being sent. Deleting is done in small batches so that it never holds a long lock.
/// </summary>
public static class NotificationRetention
{
    private const int BatchSize = 1000;

    public static async Task<int> PurgeAsync(ApplicationDbContext context, DateTime readBefore, CancellationToken ct = default)
    {
        int purged = 0;
        while (!ct.IsCancellationRequested)
        {
            var ids = await context.Notifications
                .Where(n => n.EstLue && n.DateLecture != null && n.DateLecture < readBefore
                            && !context.CourrielsSortants.Any(c => c.NotificationId == n.Id
                                && (c.Statut == StatutCourriel.EnAttente || c.Statut == StatutCourriel.EnCours)))
                .OrderBy(n => n.DateLecture)
                .Select(n => n.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (ids.Count == 0) break;

            await using var transaction = await context.Database.BeginTransactionAsync(ct);
            await context.CourrielsSortants.Where(c => c.NotificationId != null && ids.Contains(c.NotificationId.Value)).ExecuteDeleteAsync(ct);
            purged += await context.Notifications.Where(n => ids.Contains(n.Id)).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);

            if (ids.Count < BatchSize) break;
        }

        return purged;
    }
}

/// <summary>
/// Finished e-mails (sent or failed for good) that belong to no notification — announcements, security alerts — are not removed with
/// a notification, so they are deleted here once they are older than the retention period. A message still waiting is never deleted.
/// </summary>
public static class EmailRetention
{
    private const int BatchSize = 1000;

    public static async Task<int> PurgeFinishedAsync(ApplicationDbContext context, DateTime createdBefore, CancellationToken ct = default)
    {
        int purged = 0;
        while (!ct.IsCancellationRequested)
        {
            var ids = await context.CourrielsSortants
                .Where(c => c.NotificationId == null && c.DateCreation < createdBefore
                            && (c.Statut == StatutCourriel.Envoye || c.Statut == StatutCourriel.Echec))
                .OrderBy(c => c.DateCreation)
                .Select(c => c.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (ids.Count == 0) break;

            purged += await context.CourrielsSortants.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync(ct);
            if (ids.Count < BatchSize) break;
        }

        return purged;
    }
}

/// <summary>Runs <see cref="NotificationRetention"/> and <see cref="EmailRetention"/> at start-up and then every few hours.</summary>
public sealed class NotificationCleanupService(
    IServiceScopeFactory scopes, IOptions<NotificationOptions> options, IOptions<EmailOptions> email,
    IOptions<BackgroundServicesOptions> background, TimeProvider time, ILogger<NotificationCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!background.Value.NotificationPurgeEnabled)
        {
            logger.LogWarning("Notification purge is disabled (BackgroundServices:NotificationPurgeEnabled=false).");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(options.Value.CleanupIntervalHours), time);
        try
        {
            do
            {
                await RunOnceAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Application stopping.
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            if (!scope.ServiceProvider.GetRequiredService<SchemaState>().IsReady) return; // schema not ready: nothing to purge yet
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cutoff = time.GetLocalNow().DateTime.AddMonths(-options.Value.ReadRetentionMonths);

            int purged = await NotificationRetention.PurgeAsync(context, cutoff, ct);
            if (purged > 0) logger.LogInformation("{Count} old read notification(s) deleted.", purged);

            var emailCutoff = time.GetLocalNow().DateTime.AddMonths(-email.Value.FinishedRetentionMonths);
            int emails = await EmailRetention.PurgeFinishedAsync(context, emailCutoff, ct);
            if (emails > 0) logger.LogInformation("{Count} old finished e-mail(s) deleted.", emails);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Database momentarily unreachable: the next pass tries again.
            logger.LogError(ex, "Notification purge failed.");
        }
    }
}
