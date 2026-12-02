namespace ged_banque.Tests.Infrastructure;

/// <summary>Finds the repository root (the folder holding ged_banque.slnx) from the test output folder.</summary>
internal static class RepositoryPaths
{
    public static string Root { get; } = FindRoot();

    public static string AppProject => Path.Combine(Root, "ged_banque");

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ged_banque.slnx")))
            directory = directory.Parent;

        return directory?.FullName
               ?? throw new InvalidOperationException("ged_banque.slnx not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Source files of the application, without build output and EF migrations.</summary>
    public static IEnumerable<string> AppSourceFiles(params string[] extensions) =>
        Directory.EnumerateFiles(AppProject, "*.*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f =>
            {
                var relative = Path.GetRelativePath(AppProject, f).Replace('\\', '/');
                return !relative.StartsWith("bin/") && !relative.StartsWith("obj/")
                       && !relative.StartsWith("Data/Migrations/") && !relative.StartsWith("wwwroot/lib/");
            });
}
