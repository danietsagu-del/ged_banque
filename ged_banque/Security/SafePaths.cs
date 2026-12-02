using System.Text.RegularExpressions;

namespace ged_banque.Security;

/// <summary>Containment of paths under a root, and clean file-name parts.</summary>
public static partial class SafePaths
{
    /// <summary>
    /// True when <paramref name="candidate"/> resolves under <paramref name="root"/>: both are fully resolved, the root
    /// is compared WITH its trailing separator (so "C:\data2" is not under "C:\data"), case-insensitively.
    /// </summary>
    public static bool IsUnderRoot(string root, string candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate) || LooksDangerous(candidate)) return false;

        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(candidate);
        return full.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Device paths (\?\ and \.\), alternate data streams (a colon after the drive) and NUL characters.</summary>
    public static bool LooksDangerous(string path)
    {
        if (path.Contains('\0')) return true;
        string normalized = path.Replace('/', '\\');
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal) || normalized.StartsWith(@"\\.\", StringComparison.Ordinal)) return true;

        // A drive letter ("C:") may carry the only colon; any other colon is an alternate data stream.
        int firstColon = normalized.IndexOf(':');
        return firstColon >= 0 && (firstColon != 1 || normalized.IndexOf(':', 2) >= 0);
    }

    /// <summary>True for a reparse point (symbolic link, junction): never followed.</summary>
    public static bool IsReparsePoint(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// True when a reparse point (junction, symbolic link) lies between <paramref name="root"/> (excluded: it is configured by the
    /// administrator) and <paramref name="path"/> (included), or when <paramref name="path"/> is not under <paramref name="root"/>.
    /// <see cref="Path.GetFullPath(string)"/> does not resolve junctions, so a path that LOOKS under the root can lead outside it
    /// through a junction in an intermediate folder: every segment is checked, one call per segment.
    /// </summary>
    public static bool HasReparsePointBetween(string root, string path)
    {
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string current = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase)) return false;
        if (!IsUnderRoot(fullRoot, current)) return true;

        while (current.Length > fullRoot.Length)
        {
            if (IsReparsePoint(current)) return true;
            current = Path.GetDirectoryName(current) ?? string.Empty;
        }
        return false;
    }

    /// <summary>Keeps letters, digits, '.', '_' and '-' only: the result is safe inside a file name or a ZIP entry name.</summary>
    public static string SanitizeFileNamePart(string value)
    {
        string cleaned = UnsafeCharacters().Replace(value ?? string.Empty, "_").TrimStart('.');
        return cleaned.Length == 0 ? "document" : cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex UnsafeCharacters();
}
