using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ged_banque.Security;

/// <summary>
/// Looks inside an Office file whose first bytes already matched its extension (see <see cref="FileContentValidator"/>): an
/// Office Open XML file (.docx, .xlsx) must be a sane ZIP package without a macro project, and a legacy file (.doc, .xls) must
/// not carry a VBA project. Only the ZIP directory, one small part ([Content_Types].xml) and the OLE directory entries are read:
/// nothing else is decompressed.
/// </summary>
public static class OfficeContainerCheck
{
    public const int MaxZipEntries = 10_000;
    public const long MaxZipCentralDirectoryBytes = 4 * 1024 * 1024;
    public const long MaxZipUncompressedBytes = 2L * 1024 * 1024 * 1024;
    public const long MaxContentTypesBytes = 1024 * 1024;

    public const string MacrosRefusal = "Le fichier Office contient des macros.";
    public const string MalformedRefusal = "Le fichier Office est illisible ou anormal.";

    // Names of the OLE storages and streams that hold a VBA project (Word: Macros/VBA, Excel: _VBA_PROJECT_CUR/VBA).
    private static readonly string[] VbaEntryNames = ["VBA", "_VBA_PROJECT", "_VBA_PROJECT_CUR", "Macros"];

    // A macro project declared in [Content_Types].xml (the part itself may have any name: it is found through a relationship).
    private static readonly string[] MacroContentTypes = ["vbaProject", "macroEnabled"];

    private const int OleHeaderBytes = 512;
    private const int OleEntryBytes = 128;
    private const int OleNameBytes = 64;
    private const int OleReadBlockBytes = OleEntryBytes * 512;

    /// <summary>True for the Office extensions this check looks inside.</summary>
    public static bool Applies(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".docx" or ".xlsx" or ".doc" or ".xls";

    /// <summary>Null when the file may be stored, otherwise the French reason. Other extensions always pass.</summary>
    public static string? Check(string fileName, Stream content)
    {
        string extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension switch
        {
            ".docx" or ".xlsx" => CheckOpenXml(content),
            ".doc" or ".xls" => CheckOle(content),
            _ => null
        };
    }

    private static string? CheckOpenXml(Stream content)
    {
        try
        {
            // The size of the directory is read from the end record BEFORE ZipArchive builds one object per directory entry.
            if (content.CanSeek && !DirectoryIsBounded(content)) return MalformedRefusal;
            if (content.CanSeek) content.Position = 0;

            using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
            var entries = zip.Entries;
            if (entries.Count > MaxZipEntries) return MalformedRefusal;

            ZipArchiveEntry? contentTypes = null;
            bool relationships = false;
            long total = 0;
            foreach (var entry in entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
                {
                    if (contentTypes != null) return MalformedRefusal; // two declarations: which one a reader uses is unknown
                    contentTypes = entry;
                }
                if (name.Equals("_rels/.rels", StringComparison.OrdinalIgnoreCase)) relationships = true;
                if (Path.GetFileName(name).Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase)) return MacrosRefusal;

                if (entry.Length < 0 || entry.CompressedLength < 0) return MalformedRefusal;
                total += entry.Length;
                if (total > MaxZipUncompressedBytes) return MalformedRefusal;
            }

            if (contentTypes is null || !relationships || contentTypes.Length > MaxContentTypesBytes) return MalformedRefusal;
            return DeclaresMacros(contentTypes) ? MacrosRefusal : null;
        }
        catch (InvalidDataException) { return MalformedRefusal; }
        catch (NotSupportedException) { return MalformedRefusal; }
    }

    // The part may be UTF-8 or UTF-16 (little or big endian): with its NUL bytes removed, the ASCII words searched read the same.
    private static bool DeclaresMacros(ZipArchiveEntry contentTypes)
    {
        using var stream = contentTypes.Open();
        // ZipArchive never reads past the declared size: the buffer is exactly that size (already bounded by MaxContentTypesBytes).
        var buffer = new byte[contentTypes.Length];
        int read = ReadFully(stream, buffer);
        var ascii = buffer.AsSpan(0, read).ToArray().Where(b => b != 0).ToArray();
        string text = Encoding.UTF8.GetString(ascii);
        return MacroContentTypes.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));
    }

    // End of central directory record (22 bytes + a comment of up to 65 535 bytes), and its ZIP64 form when the counts overflow.
    // Internal for the tests: ZipArchive refuses most of these files too, but only AFTER it has built the whole directory.
    internal static bool DirectoryIsBounded(Stream content)
    {
        long length = content.Length;
        int tail = (int)Math.Min(length, 22 + ushort.MaxValue);
        var buffer = new byte[tail];
        content.Position = length - tail;
        if (ReadFully(content, buffer) != tail) return false;

        int eocd = -1;
        for (int i = tail - 22; i >= 0; i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i)) == 0x06054b50) { eocd = i; break; }
        if (eocd < 0) return false;

        ulong entries = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(eocd + 10));
        ulong directoryBytes = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(eocd + 12));
        if (entries == ushort.MaxValue || directoryBytes == uint.MaxValue)
        {
            // ZIP64: the locator (20 bytes) sits just before the end record and gives the offset of the ZIP64 end record.
            if (eocd < 20 || BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(eocd - 20)) != 0x07064b50) return false;
            ulong zip64Offset = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(eocd - 20 + 8));
            if (zip64Offset > (ulong)(length - 56)) return false;
            var record = new byte[56];
            content.Position = (long)zip64Offset;
            if (ReadFully(content, record) != 56 || BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06064b50) return false;
            entries = BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(32));
            directoryBytes = BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(40));
        }

        return entries <= MaxZipEntries && directoryBytes <= MaxZipCentralDirectoryBytes;
    }

    // Every 128-byte-aligned position after the 512-byte header is read as a possible directory entry (a directory sector always
    // starts on a sector boundary, a multiple of 512, and holds entries of 128 bytes). No FAT chain is followed: the work is bounded
    // by the file size, a crafted chain cannot loop, and an orphan entry is seen too. Read by blocks of 64 KB.
    private static string? CheckOle(Stream content)
    {
        if (content.CanSeek) content.Position = 0;
        if (ReadFully(content, new byte[OleHeaderBytes]) < OleHeaderBytes) return null;

        var block = new byte[OleReadBlockBytes];
        int read;
        while ((read = ReadFully(content, block)) >= OleEntryBytes)
        {
            for (int offset = 0; offset + OleEntryBytes <= read; offset += OleEntryBytes)
                if (IsVbaEntry(block.AsSpan(offset, OleEntryBytes))) return MacrosRefusal;
            if (read < block.Length) break;
        }
        return null;
    }

    /// <summary>
    /// A storage or stream whose name is a VBA project name, read in two ways so that no reader sees a name this check missed:
    /// by the declared length (an impossible length is taken as the whole 64-byte name area), and up to the first NUL.
    /// </summary>
    internal static bool IsVbaEntry(ReadOnlySpan<byte> entry)
    {
        byte type = entry[66];                               // 1 = storage, 2 = stream
        if (type is not (1 or 2)) return false;

        int declared = entry[64] | (entry[65] << 8);         // length in bytes, terminating NUL included
        // An impossible length gives no name by length (read over the whole area, it could never be a VBA name: the NUL reading covers it).
        string byLength = declared is >= 4 and <= OleNameBytes ? Encoding.Unicode.GetString(entry[..((declared & ~1) - 2)]) : string.Empty;
        string area = Encoding.Unicode.GetString(entry[..OleNameBytes]);
        int nul = area.IndexOf('\0');
        string byNul = nul >= 0 ? area[..nul] : area;

        return IsVbaName(byLength) || IsVbaName(byNul);
    }

    private static bool IsVbaName(string name) => VbaEntryNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0) break;
            total += read;
        }
        return total;
    }
}
