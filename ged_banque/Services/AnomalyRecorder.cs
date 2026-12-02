using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>Writes a line of the anomalies journal (a refused or suspicious request) for the current person.</summary>
public interface IAnomalyRecorder
{
    Task RecordAsync(TypeAnomalie type, string description, Guid? documentId = null, CancellationToken cancellationToken = default);
}

public sealed class AnomalyRecorder(ApplicationDbContext db, ICurrentUser currentUser, TimeProvider time, IHttpContextAccessor httpContext)
    : IAnomalyRecorder
{
    public async Task RecordAsync(TypeAnomalie type, string description, Guid? documentId = null, CancellationToken cancellationToken = default)
    {
        var employee = await currentUser.GetEmployeAsync();
        DateTime now = time.GetLocalNow().DateTime;
        Guid? employeeId = employee?.Id;

        // At most one anomaly per user, document and type per hour: a script hammering a forbidden
        // address must not flood the journal.
        bool alreadyRecorded = await db.AnomaliesLog.AnyAsync(a =>
            a.TypeAnomalie == type && a.DocumentId == documentId && a.EmployeId == employeeId
            && a.DateHeure >= now.AddHours(-1), cancellationToken);
        if (alreadyRecorded) return;

        // Where the request comes from (browser-supplied, so restricted to its known values).
        string origin = httpContext.HttpContext?.Request.Headers["Sec-Fetch-Site"].ToString() ?? string.Empty;
        if (origin is "same-origin" or "same-site" or "cross-site" or "none")
            description += $" [origine : {origin}]";

        db.AnomaliesLog.Add(new AnomalieLog
        {
            TypeAnomalie = type,
            Description = description,
            DateHeure = now,
            EstResolue = false,
            EmployeId = employee?.Id,
            DocumentId = documentId
        });

        await db.SaveChangesAsync(cancellationToken);
    }
}
