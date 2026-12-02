using System.Text.RegularExpressions;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Source-level rules of the plan (item 0.4). They read the application sources, not the compiled code.</summary>
public sealed class ArchitectureTests
{
    [Fact]
    public void No_source_file_reads_the_system_clock_directly()
    {
        // The clock is injected (TimeProvider) so that tests can control time.
        var offenders = RepositoryPaths.AppSourceFiles(".cs", ".cshtml")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bDateTime\.(Now|UtcNow)\b"))
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f))
            .ToList();

        Assert.True(offenders.Count == 0,
            "Use TimeProvider.GetLocalNow() instead of DateTime.Now/UtcNow in: " + string.Join(", ", offenders));
    }

    // Audit rows and anomaly rows are visible in the application: they must never carry exception text or
    // physical paths (those go to the technical log only).
    private static readonly string[] AuditCalls = ["JournaliserAsync(", "JournaliserTentativeAsync(", "JournaliserAnomalieAsync("];

    internal static IEnumerable<string> TechnicalLeaksInAuditCalls(string source)
    {
        foreach (var call in AuditCalls)
        {
            for (var index = source.IndexOf(call, StringComparison.Ordinal); index >= 0;
                 index = source.IndexOf(call, index + call.Length, StringComparison.Ordinal))
            {
                var open = index + call.Length - 1;
                var depth = 0;
                var end = open;
                for (; end < source.Length; end++)
                {
                    if (source[end] == '(') depth++;
                    else if (source[end] == ')' && --depth == 0) break;
                }

                var arguments = source[open..Math.Min(end + 1, source.Length)];

                if (Regex.IsMatch(arguments, @"\b(ex|exception|e)\.(Message|ToString|StackTrace|InnerException|Data)\b"))
                    yield return $"{call} receives exception text: {arguments.Trim()[..Math.Min(90, arguments.Trim().Length)]}";

                // A file NAME is fine; a stored physical path is not.
                var withoutFileNames = Regex.Replace(arguments, @"Path\.GetFileName\([^()]*\)", string.Empty);
                if (Regex.IsMatch(withoutFileNames, @"\.Chemin\w*\b|\bCheminRacine\b"))
                    yield return $"{call} receives a physical path: {arguments.Trim()[..Math.Min(90, arguments.Trim().Length)]}";
            }
        }
    }

    [Fact]
    public void The_audit_leak_detector_catches_what_it_is_meant_to_catch()
    {
        Assert.NotEmpty(TechnicalLeaksInAuditCalls("await _audit.JournaliserAsync(u, t, c, $\"Échec : {ex.Message}\");"));
        Assert.NotEmpty(TechnicalLeaksInAuditCalls("await JournaliserAnomalieAsync(x, $\"{exception.ToString()}\");"));
        Assert.NotEmpty(TechnicalLeaksInAuditCalls("await _audit.JournaliserAsync(u, t, c, version.CheminFichier);"));
        Assert.Empty(TechnicalLeaksInAuditCalls("await _audit.JournaliserAsync(u, t, c, Path.GetFileName(d.CheminFichierTemporaire));"));
        Assert.Empty(TechnicalLeaksInAuditCalls("await _audit.JournaliserAsync(u, t, c, \"Échec (détail dans le journal technique).\");"));
    }

    [Fact]
    public void No_audit_or_anomaly_call_receives_exception_text_or_a_physical_path()
    {
        var offenders = RepositoryPaths.AppSourceFiles(".cs")
            .SelectMany(f => TechnicalLeaksInAuditCalls(File.ReadAllText(f))
                .Select(leak => $"{Path.GetRelativePath(RepositoryPaths.Root, f)}: {leak}"))
            .ToList();

        Assert.True(offenders.Count == 0, "Technical text in audit rows: " + string.Join(" | ", offenders));
    }


    // Plan item 1.1: access decisions read the roles from the DATABASE (AccessSubject), never from the cookie.
    // [Authorize(Roles = ...)] attributes stay as a first filter; Razor views may use IsInRole to show or hide a button.
    internal static IEnumerable<string> CookieRoleDecisions(string source) =>
        Regex.Matches(source, @"\bUser\.IsInRole\s*\(").Select(m => m.Value);

    [Fact]
    public void The_cookie_role_detector_catches_what_it_is_meant_to_catch()
    {
        Assert.NotEmpty(CookieRoleDecisions("if (User.IsInRole(RoleNames.Editeur)) return;"));
        Assert.NotEmpty(CookieRoleDecisions("HttpContext.User.IsInRole (\"X\")"));
        Assert.Empty(CookieRoleDecisions("subject.IsAdmin && _userManager.IsInRoleAsync(u, r)"));
    }

    [Fact]
    public void No_controller_or_service_decides_access_from_the_cookie_roles()
    {
        var offenders = RepositoryPaths.AppSourceFiles(".cs")
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}Controllers{Path.DirectorySeparatorChar}")
                        || f.Contains($"{Path.DirectorySeparatorChar}Services{Path.DirectorySeparatorChar}"))
            .Where(f => CookieRoleDecisions(File.ReadAllText(f)).Any())
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f))
            .ToList();

        Assert.True(offenders.Count == 0,
            "Use ICurrentUser.GetSubjectAsync() (roles read from the database) instead of User.IsInRole in: " + string.Join(", ", offenders));
    }

    // Plan item 1.8: nothing technical reaches the user: no exception text in a controller response, no physical root in a view.
    [Fact]
    public void Controllers_never_show_exception_text_and_views_never_show_the_storage_root()
    {
        var controllerOffenders = RepositoryPaths.AppSourceFiles(".cs")
            .Where(f => f.Contains($"{Path.DirectorySeparatorChar}Controllers{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bex\.Message\b|\bexception\.Message\b"))
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f)).ToList();
        Assert.True(controllerOffenders.Count == 0, "Exception text in a controller (log it, show a generic sentence): " + string.Join(", ", controllerOffenders));

        var viewOffenders = RepositoryPaths.AppSourceFiles(".cshtml")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"CheminRacine|CheminRacineFichiersHistoriques|ex\.Message"))
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f)).ToList();
        Assert.True(viewOffenders.Count == 0, "Physical root or exception text in a view: " + string.Join(", ", viewOffenders));
    }
    [Fact]
    public void Configuration_is_only_read_by_Program_and_the_options_folder()
    {
        // Everything else receives typed options (IOptions<T>). The emergency command builds its own minimal host (Cli/AdminHost.cs)
        // and reads the same two settings as Program.cs: the connection string and the key folder.
        var offenders = RepositoryPaths.AppSourceFiles(".cs")
            .Where(f =>
            {
                var relative = Path.GetRelativePath(RepositoryPaths.AppProject, f).Replace('\\', '/');
                return relative != "Program.cs" && relative != "Cli/AdminHost.cs" && !relative.StartsWith("Options/");
            })
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bIConfiguration\b|\.GetConnectionString\("))
            .Select(f => Path.GetRelativePath(RepositoryPaths.Root, f))
            .ToList();

        Assert.True(offenders.Count == 0,
            "Inject IOptions<T> instead of IConfiguration in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void A_stored_file_leaves_the_application_only_through_ServedFile()
    {
        // Streams opened on the storage must be handed to ServedFile (Content-Disposition decided in ONE place): a controller that
        // wraps OuvrirLecture/LireAsync in its own File(...) would bypass it.
        var offenders = RepositoryPaths.AppSourceFiles(".cs")
            .Where(f => f.Contains("Controllers"))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), @"return File\([^;]*(OuvrirLecture|LireAsync)"))
            .Select(Path.GetFileName).ToList();

        Assert.Empty(offenders);
    }
}
