using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>The figures above a list of documents, and which documents of the page the person has not opened yet.</summary>
/// <param name="Online">Documents in force that the person may see in this list (filters typed in the form left aside).</param>
/// <param name="Archived">Archived documents the person may see in this list.</param>
/// <param name="PublishedThisMonth">Documents of the list published since the first day of the current month.</param>
/// <param name="UnreadForYou">Documents of the list with a publication notification the person has not read (one per document).</param>
/// <param name="UnreadOnPage">The documents of the page shown with the "new" mark.</param>
public sealed record DocumentListSummary(int Online, int Archived, int PublishedThisMonth, int UnreadForYou, IReadOnlySet<Guid> UnreadOnPage)
{
    public static DocumentListSummary Empty => new(0, 0, 0, 0, new HashSet<Guid>());
}

public interface IDocumentListStats
{
    /// <param name="visible">The list's own query (access policy and space), without the filters the person typed.</param>
    /// <param name="employeId">The person's employee record; none means nothing is unread.</param>
    /// <param name="pageIds">The documents shown on the current page.</param>
    /// <param name="now">Local time of the bank, for "this month".</param>
    /// <param name="withFigures">False when only the results are refreshed (the figures sit outside them): the counts are skipped.</param>
    Task<DocumentListSummary> ComputeAsync(
        IQueryable<Document> visible, Guid? employeId, IReadOnlyCollection<Guid> pageIds, DateTime now, bool withFigures = true,
        CancellationToken ct = default);
}

/// <summary>
/// Reads only. "Unread" is the same signal as the badge of the space in the sidebar: a publication notification addressed to the
/// person and not read yet (opening the document reads it). Counted per document here, since the tile speaks of documents.
/// </summary>
public sealed class DocumentListStats(ApplicationDbContext db) : IDocumentListStats
{
    public async Task<DocumentListSummary> ComputeAsync(
        IQueryable<Document> visible, Guid? employeId, IReadOnlyCollection<Guid> pageIds, DateTime now, bool withFigures = true,
        CancellationToken ct = default)
    {
        int online = 0, archived = 0, thisMonth = 0;
        if (withFigures)
        {
            var monthStart = new DateTime(now.Year, now.Month, 1);
            var nextMonth = monthStart.AddMonths(1);

            // One grouped query for the three counts by status.
            var byStatus = await visible
                .GroupBy(d => d.Statut)
                .Select(g => new
                {
                    Statut = g.Key,
                    Count = g.Count(),
                    ThisMonth = g.Count(d => d.DatePublication >= monthStart && d.DatePublication < nextMonth)
                })
                .ToListAsync(ct);

            online = byStatus.Where(s => s.Statut == StatutDocument.EnCours).Sum(s => s.Count);
            archived = byStatus.Where(s => s.Statut == StatutDocument.Archive).Sum(s => s.Count);
            thisMonth = byStatus.Sum(s => s.ThisMonth);
        }

        if (employeId is not { } me) return new DocumentListSummary(online, archived, thisMonth, 0, new HashSet<Guid>());

        // The unread publications of this person whose document is in this list (so still visible to them), one per document.
        // A person's unread publications are few: they are read once, then counted and matched with the page in memory.
        var unreadDocuments = (await db.Notifications.AsNoTracking()
                .Where(n => n.DestinataireId == me && !n.EstLue && n.Type == TypeNotification.DocumentPublished && n.DocumentId != null)
                .Select(n => n.DocumentId!.Value)
                .Where(id => visible.Any(d => d.Id == id))
                .Distinct()
                .ToListAsync(ct))
            .ToHashSet();

        var onPage = pageIds.Where(unreadDocuments.Contains).ToHashSet();
        return new DocumentListSummary(online, archived, thisMonth, unreadDocuments.Count, onPage);
    }
}
