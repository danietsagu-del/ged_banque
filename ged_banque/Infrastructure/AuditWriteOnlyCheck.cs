using ged_banque.Options;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Infrastructure;

/// <summary>
/// The audit tables (AuditLogs, AnomaliesLog) are INSERT-only for the
/// application: scripts/sql-least-privilege.sql denies it UPDATE and DELETE on them. Nothing else would notice that the script was
/// never applied (an application account left db_owner, for example), so the EFFECTIVE permissions of the connection are read (<c>fn_my_permissions</c>). Reported by /sante/pret ("audit") and
/// on the Supervision page; never a refusal to start. Off where <see cref="AuditOptions.RequireWriteOnly"/> is false (Development,
/// the test host).
/// </summary>
public static class AuditWriteOnlyCheck
{
    /// <summary>True when the connection may UPDATE or DELETE a row of an audit table.</summary>
    public static async Task<bool> CanRewriteAuditAsync(DbContext db, CancellationToken cancellationToken = default)
    {
        int rights = await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM (
                SELECT permission_name FROM fn_my_permissions('dbo.AuditLogs', 'OBJECT')
                UNION ALL
                SELECT permission_name FROM fn_my_permissions('dbo.AnomaliesLog', 'OBJECT')) AS p
            WHERE p.permission_name IN ('UPDATE', 'DELETE')
            """).SingleAsync(cancellationToken);
        return rights > 0;
    }
}
