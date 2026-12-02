using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using ged_banque.Models.Enums;
using ged_banque.Security;
using ged_banque.Services;
using Xunit;

namespace ged_banque.Tests;

/// <summary>The content checks shared by the upload gate and the import: Office containers, junctions, and who may create an archived document.</summary>
public sealed class OfficeContentCheckTests
{
    // ---- Office Open XML (.docx, .xlsx) ----

    private static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var stream = entry.Open();
                stream.Write(content);
            }
        return memory.ToArray();
    }

    private static readonly (string, byte[]) ContentTypes = ("[Content_Types].xml", "<Types><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>"u8.ToArray());
    private static readonly (string, byte[]) Rels = ("_rels/.rels", "<Relationships/>"u8.ToArray());
    private static readonly (string, byte[]) Body = ("word/document.xml", "<w:document/>"u8.ToArray());

    private static byte[] Package(params (string Name, byte[] Content)[] parts) => Zip([ContentTypes, Rels, .. parts]);

    // Rewrites the sizes the CENTRAL DIRECTORY declares for one entry (what the check reads; nothing is decompressed).
    private static byte[] WithDeclaredSizes(byte[] zip, string entryName, uint compressed, uint uncompressed)
    {
        var name = Encoding.UTF8.GetBytes(entryName);
        for (int i = 0; i + 46 <= zip.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) != 0x02014b50) continue;
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(i + 28));
            if (!zip.AsSpan(i + 46, nameLength).SequenceEqual(name)) continue;
            BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(i + 20), compressed);
            BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(i + 24), uncompressed);
            return zip;
        }
        throw new InvalidOperationException("entry not found");
    }

    private static int EndRecord(byte[] zip)
    {
        for (int i = zip.Length - 22; i >= 0; i--)
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) == 0x06054b50) return i;
        throw new InvalidOperationException("no end record");
    }

    private static string? Office(string name, byte[] content) => OfficeContainerCheck.Check(name, new MemoryStream(content));

    [Fact]
    public void An_open_xml_package_passes_and_every_bound_refuses_on_its_side()
    {
        Assert.Null(Office("a.docx", Package(Body)));
        Assert.Null(Office("a.XLSX", Package(("xl/workbook.xml", "<workbook/>"u8.ToArray()))));
        Assert.Null(Office("a.docx", Package(("Word\\document.xml", [1]))));                                  // backslash names are read too
        Assert.Null(Office("a.docx", Zip(("[CONTENT_TYPES].XML", ContentTypes.Item2), ("_RELS/.RELS", Rels.Item2), Body))); // any case

        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip(Body)));                      // any ZIP is not an Office file
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip(ContentTypes, Body)));        // no package relationships
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip(Rels, Body)));                // no content types
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", "PK\u0003\u0004 not a zip at all"u8.ToArray()));
        Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.docx", Package(("word/vbaProject.bin", [1]))));
        Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.xlsx", Package(("xl/VBAPROJECT.BIN", [1]))));
        Assert.Null(Office("a.docx", Package(("word/vbaProject.bin.txt", [1]))));                             // the name, not a prefix

        // A macro project declared by its content type, whatever the name of its part.
        foreach (var declared in new[] { "application/vnd.ms-office.vbaProject", "application/vnd.ms-word.document.macroEnabled.main+xml" })
            Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.docx", Zip(
                ("[Content_Types].xml", Encoding.UTF8.GetBytes($"<Types><Override PartName=\"/word/evil.bin\" ContentType=\"{declared}\"/></Types>")),
                Rels, ("word/evil.bin", [1]))));

        // Whatever its encoding (UTF-16 is allowed for an XML part), and a second declaration is refused.
        foreach (var encoding in new Encoding[] { Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8 })
            Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.docx", Zip(
                ("[Content_Types].xml", [.. encoding.GetPreamble(), .. encoding.GetBytes("<Types><Override PartName=\"/word/evil.bin\" ContentType=\"application/vnd.ms-office.vbaProject\"/></Types>")]),
                Rels, ("word/evil.bin", [1]))));
        Assert.Null(Office("a.docx", Zip(("[Content_Types].xml", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<Types/>")]), Rels)));
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip(
            ("[Content_Types].xml", "<Types><Default ContentType=\"application/vnd.ms-office.vbaProject\"/></Types>"u8.ToArray()),
            Rels, ContentTypes)));
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip(ContentTypes, Rels, ContentTypes)));

        // A part longer than its declared size is read up to that size only (ZipArchive stops there), never beyond.
        Assert.Null(Office("a.docx", WithDeclaredSizes(Zip(("[Content_Types].xml", new byte[64]), Rels), "[Content_Types].xml", 64, 10)));

        // [Content_Types].xml is read, so it is bounded: 1 MiB passes, one byte more is refused (declared, never decompressed).
        Assert.Null(Office("a.docx", Zip(("[Content_Types].xml", new byte[OfficeContainerCheck.MaxContentTypesBytes]), Rels)));
        var bigTypes = Zip(("[Content_Types].xml", new byte[64]), Rels);
        Assert.Equal(OfficeContainerCheck.MalformedRefusal,
            Office("a.docx", WithDeclaredSizes(bigTypes, "[Content_Types].xml", 64, (uint)OfficeContainerCheck.MaxContentTypesBytes + 1)));

        // Number of entries: the limit passes, one more is refused.
        var atLimit = Enumerable.Range(0, OfficeContainerCheck.MaxZipEntries - 2).Select(i => ($"p/{i}", Array.Empty<byte>())).ToArray();
        Assert.Null(Office("a.docx", Package(atLimit)));
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Package([.. atLimit, ("p/extra", Array.Empty<byte>())])));

        // A stream that cannot seek skips the end-record bound: the count is still checked on the directory itself.
        Assert.Null(OfficeContainerCheck.Check("a.docx", new NonSeekable(Package(atLimit))));
        Assert.Equal(OfficeContainerCheck.MalformedRefusal,
            OfficeContainerCheck.Check("a.docx", new NonSeekable(Package([.. atLimit, ("p/extra", Array.Empty<byte>())]))));
    }

    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public void The_directory_is_bounded_from_the_end_record_before_it_is_read()
    {
        // The end record announces more entries, or a bigger directory, than allowed: refused before ZipArchive reads anything.
        var zip = Package(Body);
        int end = EndRecord(zip);
        var tooMany = zip.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(end + 8), OfficeContainerCheck.MaxZipEntries + 1);
        BinaryPrimitives.WriteUInt16LittleEndian(tooMany.AsSpan(end + 10), OfficeContainerCheck.MaxZipEntries + 1);
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", tooMany));
        var tooBig = zip.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(tooBig.AsSpan(end + 12), (uint)OfficeContainerCheck.MaxZipCentralDirectoryBytes + 1);
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", tooBig));

        // No end record at all (a cut file): refused.
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", zip[..end]));

        // ZIP64: the counts overflow in the end record and are read from the ZIP64 end record its locator points to.
        byte[] Zip64(ulong entries, ulong directoryBytes)
        {
            var body = zip[..end];
            var record = new byte[56];
            BinaryPrimitives.WriteUInt32LittleEndian(record, 0x06064b50);
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(32), entries);
            BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(40), directoryBytes);
            var locator = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(locator, 0x07064b50);
            BinaryPrimitives.WriteUInt64LittleEndian(locator.AsSpan(8), (ulong)body.Length);
            var eocd = zip[end..].ToArray();
            BinaryPrimitives.WriteUInt16LittleEndian(eocd.AsSpan(10), ushort.MaxValue);
            return [.. body, .. record, .. locator, .. eocd];
        }
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip64(2_000_000, 1000)));
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", Zip64(3, (ulong)OfficeContainerCheck.MaxZipCentralDirectoryBytes + 1)));
        var brokenLocator = Zip64(3, 1000);
        brokenLocator[^(22 + 20)] = 0;                                                                         // locator signature broken
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", brokenLocator));

        // The bound itself (ZipArchive refuses most of these files as well, but only after building the whole directory).
        bool Bounded(byte[] bytes) => OfficeContainerCheck.DirectoryIsBounded(new MemoryStream(bytes));
        Assert.True(Bounded(zip));
        Assert.False(Bounded(tooMany));
        Assert.False(Bounded(tooBig));
        Assert.False(Bounded(zip[..end]));
        Assert.True(Bounded(Zip64(3, 1000)));
        Assert.True(Bounded(Zip64(OfficeContainerCheck.MaxZipEntries, (ulong)OfficeContainerCheck.MaxZipCentralDirectoryBytes)));
        Assert.False(Bounded(Zip64(OfficeContainerCheck.MaxZipEntries + 1, 1000)));
        Assert.False(Bounded(Zip64(3, (ulong)OfficeContainerCheck.MaxZipCentralDirectoryBytes + 1)));
        Assert.False(Bounded(brokenLocator));
        var sizeOnlyOverflows = Zip64(2_000_000, 1000);                                                       // ZIP64 announced by the size field
        BinaryPrimitives.WriteUInt16LittleEndian(sizeOnlyOverflows.AsSpan(sizeOnlyOverflows.Length - 22 + 10), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(sizeOnlyOverflows.AsSpan(sizeOnlyOverflows.Length - 22 + 12), uint.MaxValue);
        Assert.False(Bounded(sizeOnlyOverflows));
        var pointsOutside = Zip64(3, 1000);
        BinaryPrimitives.WriteUInt64LittleEndian(pointsOutside.AsSpan(pointsOutside.Length - 22 - 20 + 8), (ulong)pointsOutside.Length);
        Assert.False(Bounded(pointsOutside));
    }

    [Fact]
    public void The_declared_total_is_bounded_without_decompressing_anything()
    {
        // 2 GiB passes, one byte more is refused (the bytes of [Content_Types].xml and _rels/.rels count too).
        var two = Package(("a.bin", new byte[8]), ("b.bin", new byte[8]));
        two = WithDeclaredSizes(two, "a.bin", 2_000_000, 1u << 30);
        uint others = (uint)(ContentTypes.Item2.Length + Rels.Item2.Length);
        Assert.Null(Office("a.docx", WithDeclaredSizes(two.ToArray(), "b.bin", 2_000_000, (1u << 30) - others)));
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, Office("a.docx", WithDeclaredSizes(two.ToArray(), "b.bin", 2_000_000, (1u << 30) - others + 1)));

        // A flat picture compresses about 1000 to 1 and is an ordinary document: no ratio rule.
        Assert.Null(Office("a.docx", WithDeclaredSizes(Package(("word/media/flat.bmp", new byte[64])), "word/media/flat.bmp", 20_000, 20_600_000)));
    }

    // ---- Legacy Office (.doc, .xls): OLE compound files ----

    private static byte[] Entry(string name, byte type, int? declaredNameBytes = null)
    {
        var entry = new byte[128];
        var encoded = Encoding.Unicode.GetBytes(name);
        encoded.CopyTo(entry, 0);
        int length = declaredNameBytes ?? encoded.Length + 2;
        entry[64] = (byte)length;
        entry[65] = (byte)(length >> 8);
        entry[66] = type;
        return entry;
    }

    private static byte[] Ole(params byte[][] sectorContent)
    {
        var header = new byte[512];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        return header.Concat(sectorContent.SelectMany(b => b)).ToArray();
    }

    [Fact]
    public void A_legacy_file_with_a_vba_storage_or_stream_is_refused_and_a_plain_one_passes()
    {
        Assert.Null(Office("a.doc", Ole(Entry("Root Entry", 5), Entry("WordDocument", 2), Entry("1Table", 2))));

        foreach (var name in new[] { "VBA", "_VBA_PROJECT", "_VBA_PROJECT_CUR", "Macros", "vba" })
        {
            Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.xls", Ole(Entry("Root Entry", 5), Entry(name, 1))));
            Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.doc", Ole(Entry("Root Entry", 5), Entry(name, 2))));
        }

        Assert.Null(Office("a.doc", Ole(Entry("VBA", 0))));                       // an unused entry is not a storage or a stream
        Assert.Null(Office("a.doc", Ole(Entry("VBA", 5))));                       // a root entry named VBA is not a project
        Assert.Null(Office("a.doc", Ole(Entry("VBAX", 1))));                      // the whole name
        Assert.Null(Office("a.doc", Ole(Entry("Macros2", 2))));

        // The name is read by its declared length AND up to its first NUL: a reader that uses either sees "VBA".
        Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.doc", Ole(Entry("VBAX", 1, declaredNameBytes: 8))));   // by length: "VBA"
        foreach (int declared in new[] { 0, 2, 6, 7, 64, 66, 130, 0xFFFF })                                          // by NUL: "VBA"
            Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.doc", Ole(Entry("VBA", 1, declaredNameBytes: declared))));
        Assert.Null(Office("a.doc", Ole(Entry("VBAX", 1, declaredNameBytes: 0xFFFF))));                            // neither: "VBAX"

        // Only 128-byte-aligned positions are directory entries: the same bytes 64 bytes further are not read as one.
        Assert.Null(Office("a.doc", Ole(new byte[64], Entry("VBA", 1))));
        Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.doc", Ole(new byte[128], new byte[128], Entry("VBA", 1))));

        // The header itself is never read as an entry, and a file shorter than an entry passes (its first bytes were checked before).
        var inHeader = Ole();
        Entry("VBA", 1).CopyTo(inHeader, 128);
        Assert.Null(Office("a.doc", inHeader));
        Assert.Null(Office("a.doc", Ole(new byte[100])));
        Assert.Null(Office("a.doc", new byte[300]));
    }

    [Fact]
    public void A_real_sized_entry_list_is_read_up_to_its_end()
    {
        var entries = Enumerable.Range(0, 5000).Select(i => Entry($"Stream{i}", 2)).Append(Entry("_VBA_PROJECT_CUR", 1)).ToArray();
        Assert.Equal(OfficeContainerCheck.MacrosRefusal, Office("a.xls", Ole(entries)));
    }

    [Fact]
    public void Other_types_are_not_looked_inside()
    {
        foreach (var name in new[] { "a.pdf", "a.png", "a.mp4", "a.docm", "a" })
        {
            Assert.False(OfficeContainerCheck.Applies(name));
            Assert.Null(Office(name, Ole(Entry("VBA", 1))));
        }
        foreach (var name in new[] { "a.doc", "a.DOCX", "a.xls", "a.Xlsx" })
            Assert.True(OfficeContainerCheck.Applies(name));
    }

    // ---- FileContentCheck: first bytes, then the container ----

    [Fact]
    public async Task The_first_bytes_are_checked_before_the_container_and_a_non_office_file_is_opened_once()
    {
        int opens = 0;
        Func<Stream> Open(byte[] bytes) => () => { opens++; return new MemoryStream(bytes); };

        var pdf = "%PDF-1.7 body"u8.ToArray();
        Assert.Null(await FileContentCheck.CheckAsync("a.pdf", pdf.Length, Open(pdf)));
        Assert.Equal(1, opens);

        opens = 0;
        var fakeDocx = "%PDF-1.7 body"u8.ToArray();
        Assert.Equal("Le contenu du fichier ne correspond pas à son type.", await FileContentCheck.CheckAsync("a.docx", fakeDocx.Length, Open(fakeDocx)));
        Assert.Equal(1, opens);

        opens = 0;
        var noOffice = Zip(Body);
        Assert.Equal(OfficeContainerCheck.MalformedRefusal, await FileContentCheck.CheckAsync("a.docx", noOffice.Length, Open(noOffice)));
        Assert.Equal(2, opens);

        var macros = Ole(Entry("Macros", 1));
        Assert.Equal(OfficeContainerCheck.MacrosRefusal, await FileContentCheck.CheckAsync("a.doc", macros.Length, Open(macros)));
        Assert.Equal("Le fichier est vide.", await FileContentCheck.CheckAsync("a.doc", 0, Open([])));

        // A stream that gives its bytes a few at a time still has its 16 first bytes read.
        var trickle = Package(Body);
        Assert.Null(await FileContentCheck.CheckAsync("a.docx", trickle.Length, () => new TrickleStream(trickle)));
    }

    private sealed class TrickleStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 3));
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], cancellationToken);
    }

    // ---- Junctions between the import root and a file ----

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        process.WaitForExit(10_000);
        Assert.True(Directory.Exists(link) && SafePaths.IsReparsePoint(link), "the junction could not be created");
    }

    [Fact]
    public void A_junction_anywhere_below_the_root_is_found_and_the_root_itself_is_not_checked()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "ged_junction_" + Guid.NewGuid().ToString("N"));
        string outside = Path.Combine(baseDir, "outside");
        string realRoot = Path.Combine(baseDir, "root");
        Directory.CreateDirectory(Path.Combine(outside, "deep"));
        Directory.CreateDirectory(Path.Combine(realRoot, "a", "b"));
        File.WriteAllText(Path.Combine(outside, "deep", "f.pdf"), "x");
        File.WriteAllText(Path.Combine(realRoot, "a", "b", "f.pdf"), "x");
        try
        {
            Junction(Path.Combine(realRoot, "a", "link"), outside);
            Junction(Path.Combine(baseDir, "rootlink"), realRoot);

            Assert.False(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(realRoot, "a", "b", "f.pdf")));
            Assert.False(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(realRoot, "a", "b")));
            Assert.False(SafePaths.HasReparsePointBetween(realRoot, realRoot));
            Assert.False(SafePaths.HasReparsePointBetween(realRoot + Path.DirectorySeparatorChar, realRoot));

            Assert.True(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(realRoot, "a", "link", "deep", "f.pdf"))); // intermediate
            Assert.True(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(realRoot, "a", "link", "deep")));
            Assert.True(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(realRoot, "a", "link")));                  // the last segment
            Assert.True(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(outside, "deep", "f.pdf")));               // not under the root
            Assert.True(SafePaths.HasReparsePointBetween(realRoot, Path.Combine(realRoot, "..", "outside", "deep")));

            // A root that IS a junction (set up by the administrator) is not a finding: only what lies below it.
            string viaRootLink = Path.Combine(baseDir, "rootlink");
            Assert.False(SafePaths.HasReparsePointBetween(viaRootLink, Path.Combine(viaRootLink, "a", "b", "f.pdf")));
            Assert.True(SafePaths.HasReparsePointBetween(viaRootLink, Path.Combine(viaRootLink, "a", "link", "deep", "f.pdf")));
        }
        finally
        {
            // Junctions first (Directory.Delete on a junction removes the link, never the target).
            foreach (var link in new[] { Path.Combine(realRoot, "a", "link"), Path.Combine(baseDir, "rootlink") })
                if (Directory.Exists(link)) Directory.Delete(link);
            Directory.Delete(baseDir, recursive: true);
        }
    }

    // ---- Who may create an archived document ----

    private static AccessSubject Subject(Guid? direction, bool active = true, params string[] roles) => new()
    {
        UserId = "u", EmployeId = direction is null ? null : Guid.NewGuid(), DirectionId = direction, IsActive = active,
        Roles = roles.ToHashSet()
    };

    [Fact]
    public void An_archived_document_is_created_by_an_administrator_anywhere_and_by_an_editor_in_their_own_direction_only()
    {
        var policy = new DocumentAccessPolicy(null!); // the rule is pure: no database
        Guid own = Guid.NewGuid(), other = Guid.NewGuid();

        Assert.True(policy.MayCreateArchivedIn(Subject(null, true, RoleNames.AdministrateurIT), other));   // admin without an Employe
        Assert.True(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.AdministrateurIT), other));
        Assert.True(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.Editeur), own));
        Assert.True(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.Editeur, RoleNames.HumanResources), own));

        Assert.False(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.Editeur), other));
        Assert.False(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.Editeur, RoleNames.HumanResources), other));
        Assert.False(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.HumanResources), own));
        Assert.False(policy.MayCreateArchivedIn(Subject(own, true, RoleNames.AgentBancaire), own));
        Assert.False(policy.MayCreateArchivedIn(Subject(own, false, RoleNames.Editeur), own));               // inactive
        Assert.False(policy.MayCreateArchivedIn(Subject(null, false, RoleNames.AdministrateurIT), own));
        Assert.False(policy.MayCreateArchivedIn(Subject(null, true, RoleNames.Editeur), own));               // no Employe

        // ImportRules on top of it: no subject = closed, and the reason says what the person may do.
        Assert.NotNull(ImportRules.ArchiveRefusal(policy, null, own));
        Assert.Null(ImportRules.ArchiveRefusal(policy, Subject(own, true, RoleNames.Editeur), own));
        Assert.Contains("de votre direction", ImportRules.ArchiveRefusal(policy, Subject(own, true, RoleNames.Editeur), other));
        Assert.Contains("vous ne pouvez pas archiver", ImportRules.ArchiveRefusal(policy, Subject(own, true, RoleNames.HumanResources), own));

        Assert.True(ImportRules.AppliesAuthor(Subject(null, true, RoleNames.AdministrateurIT)));
        Assert.False(ImportRules.AppliesAuthor(Subject(null, false, RoleNames.AdministrateurIT)));
        Assert.False(ImportRules.AppliesAuthor(Subject(own, true, RoleNames.Editeur)));
        Assert.False(ImportRules.AppliesAuthor(null));
    }
}
