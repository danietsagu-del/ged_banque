using ged_banque.Data;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ged_banque.Services;

/// <summary>A dedicated space of the sidebar (a document type created with the "dedicated space" option).</summary>
public sealed record DedicatedSpace(Guid Id, string Nom, string Slug, string? LibellePluriel, string? Icone);

/// <summary>
/// Everything the layout shows around a page: who is signed in, what the sidebar offers and its counters. Roles come from the
/// database (never from the cookie), like everywhere else.
/// </summary>
public sealed record LayoutState(
    string FullName, string Initials, string RoleLabel, bool IsAdmin, bool IsEditor, bool IsAgent, bool IsHumanResources,
    int OpenAnomalies, int PendingAccessRequests, int UnreadDecisions, int UnreadNotifications, IReadOnlyList<DedicatedSpace> Spaces,
    IReadOnlyDictionary<Guid, int> NewDocumentsByType)
{
    public static readonly LayoutState Anonymous = new("Utilisateur", "U", string.Empty, false, false, false, false, 0, 0, 0, 0, [], new Dictionary<Guid, int>());

    /// <summary>New (unread) publications of one document type: the badge of its space in the sidebar.</summary>
    public int NewDocuments(Guid typeId) => NewDocumentsByType.TryGetValue(typeId, out var count) ? count : 0;

    /// <summary>Who files access requests and sees "Mes demandes d'accès": every role but the administrator.</summary>
    public bool CanFileRequests => IsAgent || IsEditor || IsHumanResources;
}

public interface ILayoutStateProvider
{
    /// <summary>Read once per request (the layout and its parts share the answer).</summary>
    Task<LayoutState> GetAsync();
}

/// <summary>
/// One short set of queries per page instead of one per element. What changes slowly is kept for a short time: the name of the person
/// (60 s per account) and the counters only administrators see (30 s, the same for all of them). What the person acts on themselves —
/// unread notifications, decisions on their requests — and the list of spaces are read each time, so that they are never stale.
/// </summary>
public sealed class LayoutStateProvider(ICurrentUser currentUser, ApplicationDbContext db, IMemoryCache cache, INotificationService notifications) : ILayoutStateProvider
{
    private static readonly TimeSpan IdentityLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan AdminCountersLifetime = TimeSpan.FromSeconds(30);

    private Task<LayoutState>? _state;

    public Task<LayoutState> GetAsync() => _state ??= BuildAsync();

    private async Task<LayoutState> BuildAsync()
    {
        var subject = await currentUser.GetSubjectAsync();
        if (subject is null) return LayoutState.Anonymous;

        var (fullName, initials) = await cache.GetOrCreateAsync($"layout:identity:{subject.UserId}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = IdentityLifetime;
            var employe = await db.Employes.AsNoTracking().Where(e => e.UtilisateurId == subject.UserId)
                .Select(e => new { e.Prenom, e.Nom }).FirstOrDefaultAsync();
            if (employe is not null)
            {
                var name = $"{employe.Prenom} {employe.Nom}".Trim();
                var letters = $"{(employe.Prenom.Length > 0 ? employe.Prenom[0] : ' ')}{(employe.Nom.Length > 0 ? employe.Nom[0] : ' ')}".Trim().ToUpperInvariant();
                return (name, letters.Length > 0 ? letters : "U");
            }

            var email = await db.Users.AsNoTracking().Where(u => u.Id == subject.UserId).Select(u => u.Email).FirstOrDefaultAsync();
            return (email ?? "Utilisateur", (email ?? "U")[..1].ToUpperInvariant());
        });

        // The spaces are read each time: a type created a minute ago must already be in the menu.
        var spaces = await db.TypesDocument.AsNoTracking()
            .Where(t => t.EstEspaceDedie).OrderBy(t => t.Nom)
            .Select(t => new DedicatedSpace(t.Id, t.Nom, t.Slug, t.LibellePluriel, t.Icone))
            .ToListAsync();

        int anomalies = 0, pendingRequests = 0, decisions = 0, unread = 0;
        IReadOnlyDictionary<Guid, int> newDocuments = new Dictionary<Guid, int>();

        if (subject.IsAdmin)
        {
            (anomalies, pendingRequests) = await cache.GetOrCreateAsync("layout:admin-counters", async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = AdminCountersLifetime;
                return (await db.AnomaliesLog.CountAsync(a => !a.EstResolue),
                        await db.DemandesAcces.CountAsync(d => d.Statut == StatutDemandeAcces.EnAttente));
            });
        }

        if (subject.EmployeId is { } employeId)
        {
            // The bell and the badges of the spaces: read each time (never cached), from the person's own unread notifications,
            // publications of documents they may no longer see excluded.
            var counters = await notifications.CountUnreadAsync(subject);
            (unread, newDocuments) = (counters.Total, counters.NewDocumentsByType);
            if (!subject.IsAdmin && (subject.IsAgent || subject.IsEditor || subject.IsHumanResources))
                decisions = await db.DemandesAcces.CountAsync(d =>
                    d.DemandeurId == employeId && d.Statut != StatutDemandeAcces.EnAttente && !d.NotificationLue);
        }

        string roleLabel = subject.IsAdmin ? "Administrateur IT"
            : subject.IsEditor ? "Éditeur"
            : subject.IsHumanResources ? "RH" : "Agent Bancaire";

        return new LayoutState(fullName, initials, roleLabel, subject.IsAdmin, subject.IsEditor, subject.IsAgent, subject.IsHumanResources,
            anomalies, pendingRequests, decisions, unread, spaces, newDocuments);
    }
}
