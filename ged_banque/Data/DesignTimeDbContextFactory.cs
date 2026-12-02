using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ged_banque.Data;

/// <summary>
/// Used by the EF tools only (<c>dotnet ef migrations bundle</c> does not run <c>Program</c>, so no configuration, no
/// validation and no hosted service exist at that point). The real server is given to the bundle at run time with
/// <c>--connection</c>; this factory never decides which database a deployment touches.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    private const string Placeholder = @"Server=(localdb)\mssqllocaldb;Database=ged_banque_design;Integrated Security=True";

    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(Placeholder).Options;
        return new ApplicationDbContext(options);
    }
}
