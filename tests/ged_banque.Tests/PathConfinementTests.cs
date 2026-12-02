using ged_banque.Security;
using ged_banque.Services;
using ged_banque.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 1.6: paths stay under their root, references and entry names are clean, one list of file types.</summary>
public sealed class PathConfinementTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "ged_root_" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(@"..\outside.pdf")]
    [InlineData(@"sub\..\..\outside.pdf")]
    [InlineData(@"\\server\share\file.pdf")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"file.pdf:hidden")]
    [InlineData("file\0.pdf")]
    public void Dangerous_or_escaping_paths_are_refused(string relative)
    {
        Assert.True(SafePaths.LooksDangerous(relative) || !SafePaths.IsUnderRoot(Root, Path.Combine(Root, relative)));
    }

    [Fact]
    public void A_sibling_folder_sharing_the_prefix_is_not_under_the_root_and_a_child_is()
    {
        Assert.False(SafePaths.IsUnderRoot(Root, Root + "2" + Path.DirectorySeparatorChar + "a.pdf"));
        Assert.True(SafePaths.IsUnderRoot(Root, Path.Combine(Root, "document", "a.pdf")));
        Assert.True(SafePaths.IsUnderRoot(Root.ToUpperInvariant(), Path.Combine(Root, "a.pdf"))); // case-insensitive
        Assert.False(SafePaths.IsUnderRoot(Root, Root)); // the root itself is not "under" it
    }

    [Theory]
    [InlineData("PRO-0001", "PRO-0001")]
    [InlineData(@"..\..\evil", "_.._evil")]
    [InlineData("a/b\\c:d", "a_b_c_d")]
    [InlineData("....", "document")]
    public void File_name_parts_are_sanitized(string reference, string expected)
    {
        var cleaned = SafePaths.SanitizeFileNamePart(reference);
        Assert.Equal(expected, cleaned);
        Assert.DoesNotContain('/', cleaned);
        Assert.DoesNotContain('\\', cleaned);
        Assert.DoesNotContain(':', cleaned);
    }

    [Theory]
    [InlineData("NSE-0001", true)]
    [InlineData("IMP.2024_01", true)]
    [InlineData("..", false)]
    [InlineData(".hidden", false)]
    [InlineData("a/b", false)]
    [InlineData(@"a\b", false)]
    [InlineData("a:b", false)]
    [InlineData("", false)]
    public void New_references_follow_the_whitelist(string reference, bool valid) =>
        Assert.Equal(valid, DocumentReferencePolicy.IsValidForNew(reference));

    [Fact]
    public void The_allowed_types_list_is_one_and_unsafe_extensions_become_bin()
    {
        Assert.True(AllowedFileTypes.IsAllowed("a.PDF"));
        Assert.False(AllowedFileTypes.IsAllowed("a.exe"));
        Assert.False(AllowedFileTypes.IsAllowed("noextension"));
        Assert.Equal(".bin", AllowedFileTypes.SafeExtension("run.exe"));
        Assert.Equal(".pdf", AllowedFileTypes.SafeExtension("x.PDF"));
    }

    [Fact]
    public async Task The_storage_never_resolves_outside_its_root_and_reports_such_a_file_as_absent()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var outside = Path.Combine(Path.GetTempPath(), "ged_outside_" + Guid.NewGuid().ToString("N") + ".pdf");
        await File.WriteAllTextAsync(outside, "secret");
        using var scope = host.Services.CreateScope();
        var storage = scope.ServiceProvider.GetRequiredService<IStockageFichiers>();

        Assert.False(storage.Existe(outside));                        // a legacy absolute path outside the root
        Assert.False(storage.Existe("document/../../../" + Path.GetFileName(outside)));
        Assert.Equal(0, storage.ObtenirTaille(outside));              // the supervision page sums sizes: a legacy path must count as zero, not crash
        Assert.Equal(0, storage.ObtenirTaille("document/../../../" + Path.GetFileName(outside)));
        Assert.Throws<InvalidOperationException>(() => storage.OuvrirLecture("document/../../x.pdf"));
        Assert.False(storage.SupprimerDossierParentSiVide(storage.CheminRacine + Path.DirectorySeparatorChar + "x.pdf")); // never the root
        File.Delete(outside);
    }

    [Fact]
    public async Task The_import_refuses_absolute_unc_and_escaping_paths_before_touching_the_disk()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var outside = Path.Combine(Path.GetTempPath(), "ged_import_outside_" + Guid.NewGuid().ToString("N") + ".pdf");
        await File.WriteAllTextAsync(outside, "x");
        using var scope = host.Services.CreateScope();
        var import = scope.ServiceProvider.GetRequiredService<IImportDocumentsService>();
        var resolve = import.GetType().GetMethod("ResoudreFichierHistorique", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

        foreach (var path in new[] { outside, @"\\server\share\a.pdf", @"..\..\" + Path.GetFileName(outside), @"\\?\" + outside, "a.pdf:stream" })
            Assert.Null(resolve.Invoke(import, [path]));
        File.Delete(outside);
    }
}
