using System.Text.RegularExpressions;
using ged_banque.Tests.Infrastructure;
using Xunit;

namespace ged_banque.Tests;

/// <summary>
/// A scrolling table container is the positioned ancestor of what it holds. Screen-reader-only text (Bootstrap's visually-hidden is
/// absolutely positioned) inside a table header or a button would otherwise be placed against the page and widen it on a phone.
/// </summary>
public sealed class TableContainerTests
{
    [Fact]
    public void The_scrolling_table_container_is_positioned()
    {
        var css = File.ReadAllText(Path.Combine(RepositoryPaths.AppProject, "wwwroot", "css", "design", "components.css"));

        Assert.Matches(@"(^|\n)\.table-responsive\s*\{[^}]*position:\s*relative", css);
    }
}
