using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Infrastructure;

/// <summary>Recognizes database errors that deserve a friendly message instead of an error page.</summary>
public static class DatabaseErrors
{
    /// <summary>SQL Server error 547: a foreign key (or check) constraint blocks the change, typically a delete.</summary>
    public const int ConstraintViolation = 547;

    /// <summary>SQL Server errors 2601 and 2627: a unique index or constraint refuses a duplicate.</summary>
    public static bool IsUniqueViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is SqlException { Number: 2601 or 2627 })
                return true;

        return false;
    }

    public static bool IsConstraintViolation(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
            if (current is SqlException { Number: ConstraintViolation })
                return true;

        return false;
    }
}
