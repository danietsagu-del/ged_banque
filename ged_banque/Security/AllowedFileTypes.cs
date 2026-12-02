namespace ged_banque.Security;

/// <summary>The only file types the application accepts (uploads, imports, archive entries). One list, used everywhere.</summary>
public static class AllowedFileTypes
{
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".png", ".jpg", ".jpeg", ".gif", ".mp3", ".wav", ".mp4"
    };

    public static bool IsAllowed(string? fileName)
    {
        string extension = Path.GetExtension(fileName ?? string.Empty);
        return !string.IsNullOrEmpty(extension) && Extensions.Contains(extension);
    }

    /// <summary>The extension when allowed, otherwise ".bin" (never an attacker-chosen extension).</summary>
    public static string SafeExtension(string? fileName) =>
        IsAllowed(fileName) ? Path.GetExtension(fileName!).ToLowerInvariant() : ".bin";
}
