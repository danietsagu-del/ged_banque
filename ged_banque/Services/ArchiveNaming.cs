using System.Globalization;
using System.Text;
using ged_banque.Models;
using ged_banque.Security;

namespace ged_banque.Services;

/// <summary>
/// Readable names for what the archive space holds. A document archived (alone or in a mass operation) keeps its files in
/// <c>archive/{document id}/</c>, each named "REFERENCE - Title (vN).ext"; the ZIP of a mass operation is named after the
/// filter that selected the documents, followed by the archiving date. Names are plain letters, digits, spaces and hyphens:
/// accents removed, nothing a file system or a path check could object to.
/// </summary>
public static class ArchiveNaming
{
    public const int MaxTitleLength = 80;
    public const int MaxFilterNameLength = 120;

    /// <summary>"NSE-0007 - Note budget 2026 (v2).pdf"; only "NSE-0007 (v2).pdf" when the title leaves nothing usable.</summary>
    public static string DocumentFileName(Document document, VersionDocument version)
    {
        string extension = AllowedFileTypes.SafeExtension(version.CheminFichier);
        string reference = SafePaths.SanitizeFileNamePart(document.Reference);
        string title = Clean(document.Titre, MaxTitleLength);
        string name = title.Length == 0 ? reference : $"{reference} - {title}";
        return $"{name} (v{version.NumeroVersion}){extension}";
    }

    /// <summary>
    /// "Notes de service - Direction Audit - Categorie Circulaires - 2026-11-15" (no extension): the space, then each criterion of
    /// the filter that was set, then the archiving date. The filter part is shortened if needed, the date never is.
    /// </summary>
    public static string MassArchiveBaseName(string spaceLabel, IEnumerable<string> filterParts, DateTime archivedOn)
    {
        var parts = new List<string>();
        string space = Clean(spaceLabel, 40);
        parts.Add(space.Length == 0 ? "Archive" : space);
        parts.AddRange(filterParts.Select(p => Clean(p, 40)).Where(p => p.Length > 0));

        string name = string.Join(" - ", parts);
        if (name.Length > MaxFilterNameLength) name = name[..MaxFilterNameLength].TrimEnd(' ', '-', '.');
        return $"{name} - {archivedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
    }

    /// <summary>Letters (accents removed) and digits, single spaces; everything else becomes a space. Cut to <paramref name="max"/>.</summary>
    internal static string Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var builder = new StringBuilder();
        foreach (char c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            bool plain = c < 128 && (char.IsLetterOrDigit(c));
            if (plain) builder.Append(c);
            else if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
        }

        string cleaned = builder.ToString().Trim();
        if (cleaned.Length > max) cleaned = cleaned[..max].TrimEnd();
        return cleaned;
    }
}
