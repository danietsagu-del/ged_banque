using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

public enum DocumentAccess
{
    /// <summary>The document does not exist for this subject (answer 404, never "forbidden").</summary>
    NotFound,

    /// <summary>The document is visible but archived: the subject must file an access request.</summary>
    ArchiveRequestRequired,

    /// <summary>The subject may open the document.</summary>
    Granted
}

/// <summary>
/// The ONE place where "who may see or change which document" is decided. Every method takes an explicit
/// <see cref="AccessSubject"/>, so the same rules answer for the signed-in user and for another user (the
/// requester of an access request, the recipient of a notification).
/// </summary>
public interface IDocumentAccessPolicy
{
    /// <summary>Documents the subject may see (archived ones included). Used by the list, the search and the export.</summary>
    IQueryable<Document> FilterVisible(AccessSubject subject, IQueryable<Document> documents);

    /// <summary>Documents the subject may change: visible, not blocked, and (for an editor) of their own direction.</summary>
    IQueryable<Document> FilterEditable(AccessSubject subject, IQueryable<Document> documents);

    /// <summary>
    /// The documents the subject may archive or reactivate: everything editable for an administrator, the documents of their own
    /// direction for an editor. The human-resources scope (the managed types in every direction) never archives: an account that is
    /// both an editor and human resources archives as an editor only.
    /// </summary>
    IQueryable<Document> FilterArchivable(AccessSubject subject, IQueryable<Document> documents);

    Task<bool> CanArchiveAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the subject may CREATE a document that is already archived in this direction (an import of historical documents):
    /// the rule of <see cref="FilterArchivable"/> for a document that does not exist yet. An administrator anywhere, an editor in
    /// their own direction, human resources never.
    /// </summary>
    bool MayCreateArchivedIn(AccessSubject subject, Guid directionId);

    /// <summary>
    /// The announcements of the documents the subject manages: everything for an administrator; for an editor the documents of
    /// their own direction, for human resources the types they manage, and in both cases only documents they may still see.
    /// </summary>
    IQueryable<PublicationAnnouncement> FilterAnnouncementHistory(AccessSubject subject, IQueryable<PublicationAnnouncement> announcements);

    Task<DocumentAccess> EvaluateAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default);

    Task<bool> CanViewAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default);

    Task<bool> CanEditAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Superseded versions stay listed and can be previewed by everybody who may see the document (the archived versions are the
    /// history of the document: a new version never hides the previous ones). Replaces decision Q10 of the first requirements.
    /// </summary>
    bool MayViewHistory(AccessSubject subject, Guid documentDirectionId, bool managedByHumanResources);

    /// <summary>
    /// Whether the person may download a file. A bank agent only previews: the file is shown in the browser, never offered as a
    /// download (the other roles, who publish and manage the documents, may download).
    /// </summary>
    bool MayDownload(AccessSubject subject);

    /// <summary>The document is viewable (archive gate included) and, for a superseded version, <see cref="MayViewHistory"/>.</summary>
    Task<bool> CanViewVersionAsync(AccessSubject subject, Guid versionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The same rules as <see cref="FilterVisible"/>, read from the other side: every ACTIVE account with an e-mail address
    /// that would see this document (used to choose the recipients of a publication announcement).
    /// </summary>
    /// <param name="emails">When given, only the accounts with one of these addresses are looked at (the caller has at most a few dozen
    /// addresses to check: no need to load every reader of a document everybody sees).</param>
    Task<IReadOnlyList<DocumentReader>> UsersWhoMaySeeAsync(Guid documentId, IReadOnlyCollection<string>? emails = null, CancellationToken cancellationToken = default);
}

/// <summary>An account that may see a document; <see cref="DirectionId"/> is null for an administrator without an Employe.</summary>
public sealed record DocumentReader(string UserId, string Email, Guid? DirectionId, Guid? EmployeId = null);

public sealed class DocumentAccessPolicy(ApplicationDbContext db) : IDocumentAccessPolicy
{
    public IQueryable<Document> FilterVisible(AccessSubject subject, IQueryable<Document> documents)
    {
        // An inactive subject, or a non-administrator without an Employe, is refused everything.
        if (!subject.MayAccessDocuments)
            return documents.Where(_ => false);

        // Administrators see blocked and restricted documents (otherwise a block could never be lifted and access
        // requests could not be processed). An inactive document stays hidden from everyone.
        if (subject.IsAdmin)
            return documents.Where(d => d.EstActif);

        // Everyone else: active, not blocked, and public or addressed to their direction. A restricted document
        // with no authorized direction therefore matches nobody but administrators. Human resources also see every
        // document of the types they manage, whatever its direction (they import and version them); nothing more.
        var direction = subject.DirectionId!.Value;
        bool humanResources = subject.IsHumanResources;
        return documents.Where(d =>
            d.EstActif && !d.EstBloque &&
            (d.VisibleParTous || d.DirectionsAutorisees.Any(authorized => authorized.Id == direction)
             || (humanResources && d.TypeDocument.ManagedByHumanResources)));
    }

    public IQueryable<Document> FilterEditable(AccessSubject subject, IQueryable<Document> documents)
    {
        if (!subject.MayAccessDocuments || !(subject.IsAdmin || subject.IsEditor || subject.IsHumanResources))
            return documents.Where(_ => false);

        // "Not blocked" applies to everyone here, administrators included: a blocked document is first unblocked.
        var editable = FilterVisible(subject, documents).Where(d => !d.EstBloque);
        // Administrators and editors publish and version every document they may see, whatever its direction (the first
        // requirements limited the editor to their own direction: lifted). Human resources change the documents of the types they
        // manage, in every direction. Archiving stays narrower (FilterArchivable).
        if (subject.IsAdmin || subject.IsEditor)
            return editable;

        return editable.Where(d => d.TypeDocument.ManagedByHumanResources);
    }

    public IQueryable<PublicationAnnouncement> FilterAnnouncementHistory(AccessSubject subject, IQueryable<PublicationAnnouncement> announcements)
    {
        if (!subject.MayAccessDocuments || !(subject.IsAdmin || subject.IsEditor || subject.IsHumanResources))
            return announcements.Where(_ => false);
        if (subject.IsAdmin) return announcements;

        // Within their scope, only the documents they may still SEE: a blocked or inactive document, or one restricted to other
        // directions, leaves no trace in the history of anybody but an administrator.
        var visible = FilterVisible(subject, db.Documents).Select(d => d.Id);
        bool editor = subject.IsEditor, humanResources = subject.IsHumanResources;
        return announcements.Where(a => visible.Contains(a.DocumentId)
                                        && (editor || (humanResources && a.Document.TypeDocument.ManagedByHumanResources)));
    }

    public IQueryable<Document> FilterArchivable(AccessSubject subject, IQueryable<Document> documents)
    {
        if (!subject.MayAccessDocuments || !(subject.IsAdmin || subject.IsEditor))
            return documents.Where(_ => false);

        var editable = FilterVisible(subject, documents).Where(d => !d.EstBloque);
        if (subject.IsAdmin) return editable;

        var direction = subject.DirectionId!.Value;
        return editable.Where(d => d.DirectionId == direction);
    }

    public Task<bool> CanArchiveAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default) =>
        FilterArchivable(subject, db.Documents.AsNoTracking().Where(d => d.Id == documentId)).AnyAsync(cancellationToken);

    public bool MayCreateArchivedIn(AccessSubject subject, Guid directionId) =>
        subject.MayAccessDocuments && (subject.IsAdmin || (subject.IsEditor && subject.DirectionId == directionId));

    public async Task<DocumentAccess> EvaluateAsync(
        AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default)
    {
        var document = await FilterVisible(subject, db.Documents.AsNoTracking().Where(d => d.Id == documentId))
            .Select(d => new { d.Statut, d.DirectionId, d.TypeDocument.ManagedByHumanResources })
            .FirstOrDefaultAsync(cancellationToken);

        if (document is null) return DocumentAccess.NotFound;
        if (document.Statut != StatutDocument.Archive) return DocumentAccess.Granted;

        // Archived (Q6, Q7): administrators and the editor of the document's own direction open it directly;
        // everybody else, including an editor of another direction, files an access request.
        if (subject.IsAdmin) return DocumentAccess.Granted;
        if (subject.IsEditor && document.DirectionId == subject.DirectionId) return DocumentAccess.Granted;
        if (subject.IsHumanResources && document.ManagedByHumanResources) return DocumentAccess.Granted;

        return DocumentAccess.ArchiveRequestRequired;
    }

    public async Task<bool> CanViewAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default) =>
        await EvaluateAsync(subject, documentId, cancellationToken) == DocumentAccess.Granted;

    public Task<bool> CanEditAsync(AccessSubject subject, Guid documentId, CancellationToken cancellationToken = default) =>
        FilterEditable(subject, db.Documents.AsNoTracking().Where(d => d.Id == documentId)).AnyAsync(cancellationToken);

    public bool MayViewHistory(AccessSubject subject, Guid documentDirectionId, bool managedByHumanResources) =>
        subject.MayAccessDocuments; // whoever may see the document sees all its versions (the document rules still decide who that is)

    public bool MayDownload(AccessSubject subject) =>
        subject.MayAccessDocuments && (subject.IsAdmin || subject.IsEditor || subject.IsHumanResources);

    public async Task<bool> CanViewVersionAsync(AccessSubject subject, Guid versionId, CancellationToken cancellationToken = default)
    {
        var version = await db.Versions.AsNoTracking()
            .Where(v => v.Id == versionId)
            .Select(v => new { v.DocumentId, v.EstActive, v.Document.DirectionId, v.Document.TypeDocument.ManagedByHumanResources })
            .FirstOrDefaultAsync(cancellationToken);
        if (version is null) return false;

        if (!version.EstActive && !MayViewHistory(subject, version.DirectionId, version.ManagedByHumanResources)) return false;
        return await CanViewAsync(subject, version.DocumentId, cancellationToken);
    }

    public async Task<IReadOnlyList<DocumentReader>> UsersWhoMaySeeAsync(Guid documentId, IReadOnlyCollection<string>? emails = null, CancellationToken cancellationToken = default)
    {
        var document = await db.Documents.AsNoTracking()
            .Where(d => d.Id == documentId)
            .Select(d => new
            {
                d.EstActif, d.EstBloque, d.VisibleParTous, d.TypeDocument.ManagedByHumanResources,
                Authorized = d.DirectionsAutorisees.Select(a => a.Id).ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (document is null || !document.EstActif) return [];

        // Mirror of FilterVisible: an administrator sees every active document; anyone else needs an Employe and sees an
        // active, unblocked document that is public, addressed to their direction or (human resources) of a type they manage.
        var adminRoles = db.Roles.Where(r => r.Name == RoleNames.AdministrateurIT).Select(r => r.Id);
        var humanResourcesRoles = db.Roles.Where(r => r.Name == RoleNames.HumanResources).Select(r => r.Id);
        bool blocked = document.EstBloque, everyone = document.VisibleParTous, managed = document.ManagedByHumanResources;
        var authorized = document.Authorized;

        var normalized = emails?.Select(e => e.ToUpperInvariant()).ToList();
        var candidates = normalized is null
            ? db.Users.AsNoTracking()
            : db.Users.AsNoTracking().Where(u => u.NormalizedEmail != null && normalized.Contains(u.NormalizedEmail));

        var readers =
            from user in candidates
            where user.EstActif && user.Email != null
            join employe in db.Employes.AsNoTracking() on user.Id equals employe.UtilisateurId into employes
            from employe in employes.DefaultIfEmpty()
            let isAdmin = db.UserRoles.Any(ur => ur.UserId == user.Id && adminRoles.Contains(ur.RoleId))
            let isHumanResources = db.UserRoles.Any(ur => ur.UserId == user.Id && humanResourcesRoles.Contains(ur.RoleId))
            where isAdmin
                  || (employe != null && !blocked
                      && (everyone || authorized.Contains(employe.DirectionId) || (isHumanResources && managed)))
            select new DocumentReader(user.Id, user.Email!, employe == null ? null : employe.DirectionId, employe == null ? null : employe.Id);

        return await readers.ToListAsync(cancellationToken);
    }
}
