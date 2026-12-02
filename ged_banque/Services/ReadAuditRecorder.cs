using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>Writes the audit line of a read of a stored file (a download, a preview, the copy of an access request).</summary>
public interface IReadAuditRecorder
{
    /// <param name="startsANewRead">True for a request that starts a read (see <see cref="ReadAudit.StartsANewRead"/>), or for a
    /// page that is itself the start of a reading (the preview page); false for a follow-up, recorded only when no identical line
    /// of the same person is younger than <see cref="ReadAudit.Window"/>.</param>
    Task RecordAsync(Employe? employe, TypeActionAudit type, string target, string details, Guid documentId, bool startsANewRead);
}

public sealed class ReadAuditRecorder(ApplicationDbContext db, IAuditService audit, TimeProvider time) : IReadAuditRecorder
{
    public async Task RecordAsync(Employe? employe, TypeActionAudit type, string target, string details, Guid documentId, bool startsANewRead)
    {
        // Without an Employe the line names nobody, so it could cover another person's read: every request is recorded.
        if (!startsANewRead && employe != null)
        {
            DateTime since = time.GetLocalNow().DateTime - ReadAudit.Window;
            bool covered = await db.AuditLogs.AnyAsync(a => a.EmployeId == employe.Id && a.DocumentId == documentId
                && a.TypeAction == type && a.Details == details && a.DateHeure >= since);
            if (covered) return;
        }

        // Written before the file is served: if the journal fails, the read fails with it.
        await audit.JournaliserAsync(employe, type, target, details, documentId: documentId);
    }
}
