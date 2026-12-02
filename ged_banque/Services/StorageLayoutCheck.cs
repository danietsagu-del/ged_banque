using ged_banque.Security;

namespace ged_banque.Services;

/// <summary>
/// document/, archive/ and temporaire/ must be REAL folders of the one share (plan 2.1a): a junction, a symbolic link or a DFS
/// folder link would put a space on another volume or server, where a move between spaces is no longer an atomic rename
/// and the confinement to the root no longer means what it says. A space that does not exist yet is fine (created at first use).
/// </summary>
public static class StorageLayoutCheck
{
    public static readonly string[] Spaces = [EspaceStockage.Documents, EspaceStockage.Archives, EspaceStockage.Temporaire, EspaceStockage.Quarantaine];

    /// <summary>Names of the spaces that are redirected elsewhere (empty when the layout is sound or the root is unreachable).</summary>
    public static IReadOnlyList<string> Violations(string root)
    {
        var violations = new List<string>();
        try
        {
            if (!Directory.Exists(root)) return violations;

            foreach (var space in Spaces)
            {
                var folder = Path.Combine(root, space);
                if (Directory.Exists(folder) && SafePaths.IsReparsePoint(folder)) violations.Add(space);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreachable share is reported by the share check, not here.
        }

        return violations;
    }
}
