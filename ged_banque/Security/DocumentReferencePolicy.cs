using System.Text.RegularExpressions;

namespace ged_banque.Security;

/// <summary>
/// NEW references follow a whitelist. Existing references that do not (legal identifiers, kept as they are) are
/// cleaned with <see cref="SafePaths.SanitizeFileNamePart"/> every time they build a file or entry name.
/// </summary>
public static partial class DocumentReferencePolicy
{
    public static bool IsValidForNew(string? reference) => !string.IsNullOrEmpty(reference) && Allowed().IsMatch(reference);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,49}$")]
    private static partial Regex Allowed();
}
