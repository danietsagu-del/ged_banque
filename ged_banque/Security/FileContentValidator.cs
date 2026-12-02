using System.Text;

namespace ged_banque.Security;

/// <summary>Checks that the CONTENT of an upload matches the format its extension announces, and cleans its display name.</summary>
public static class FileContentValidator
{
    private static readonly byte[] Pdf = "%PDF-"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Gif87 = "GIF87a"u8.ToArray();
    private static readonly byte[] Gif89 = "GIF89a"u8.ToArray();
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] Ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
    private static readonly byte[] Id3 = "ID3"u8.ToArray();
    private static readonly byte[] Riff = "RIFF"u8.ToArray();

    /// <summary>Null when the content is acceptable, otherwise the French reason.</summary>
    public static string? Validate(string fileName, ReadOnlySpan<byte> header, long length)
    {
        if (length == 0) return "Le fichier est vide.";
        if (!AllowedFileTypes.IsAllowed(fileName)) return "Type de fichier non autorisé.";

        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        bool matches = extension switch
        {
            ".pdf" => header.StartsWith(Pdf),
            ".png" => header.StartsWith(Png),
            ".jpg" or ".jpeg" => header.StartsWith(Jpeg),
            ".gif" => header.StartsWith(Gif87) || header.StartsWith(Gif89),
            ".docx" or ".xlsx" => header.StartsWith(Zip),
            ".doc" or ".xls" => header.StartsWith(Ole),
            ".mp3" => header.StartsWith(Id3) || (header.Length >= 2 && header[0] == 0xFF && (header[1] & 0xE0) == 0xE0),
            ".wav" => header.StartsWith(Riff) && header.Length >= 12 && header.Slice(8, 4).SequenceEqual("WAVE"u8),
            ".mp4" => header.Length >= 8 && header.Slice(4, 4).SequenceEqual("ftyp"u8),
            _ => false
        };

        return matches ? null : "Le contenu du fichier ne correspond pas à son type.";
    }

    /// <summary>Control characters and bidirectional overrides removed, 200 characters at most.</summary>
    public static string DisplayName(string? fileName)
    {
        string name = Path.GetFileName(fileName ?? string.Empty);
        var clean = new StringBuilder();
        foreach (char c in name)
        {
            if (char.IsControl(c)) continue;
            if (c is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')) continue;
            clean.Append(c);
        }

        string result = clean.ToString().Trim();
        if (result.Length > 200) result = result[..200];
        return result.Length == 0 ? "fichier" : result;
    }
}
