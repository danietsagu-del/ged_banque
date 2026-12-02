using System.Text.RegularExpressions;
using ged_banque.Models;

namespace ged_banque.Services;

/// <summary>
/// What an announcement may say and to whom: it leaves from the official address of the application, so it must never be usable
/// to send a link of the author's choosing, nor hide who wrote it, nor (unless the bank allows it) reach outside the bank.
/// </summary>
public static partial class AnnouncementRules
{
    /// <summary>The refusal shown when <paramref name="found"/> (the first link met) is in the subject or the text.</summary>
    public static string LinkRefusal(string found) =>
        $"Le message ne peut pas contenir de lien (« {found} ») : seuls les liens vers la GED sont acceptés.";

    /// <summary>
    /// The first link of the text that does not lead to the application itself, or null. A link is a web, file or share address
    /// (http(s)://, ftp://, file://, smb://, even glued to a word), a script or Office scheme (javascript:, vbscript:, data:, mailto:,
    /// ms-word: ...), "www.", a network path (\\server), an IP address, or a bare domain with a common extension (exemple.com,
    /// banque.ci). Every occurrence of the application's own public address is taken out first. A text too costly to read is
    /// treated as holding a link (refused), never as clean.
    /// </summary>
    public static string? FindForeignLink(string? text, string? applicationBase)
    {
        string value = text ?? string.Empty;
        if (!string.IsNullOrEmpty(applicationBase))
            value = value.Replace(applicationBase, " ", StringComparison.OrdinalIgnoreCase);
        try
        {
            var match = LinkPattern().Match(value);
            return match.Success ? match.Value.Trim() : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return value.Length > 40 ? value[..40] + "…" : value;
        }
    }

    /// <summary>The domain of the address is one of the bank's domains, compared exactly (no suffix, no sub-domain). An empty list accepts nothing.</summary>
    public static bool IsBankAddress(string address, IReadOnlyCollection<string> bankDomains)
    {
        string domain = address[(address.LastIndexOf('@') + 1)..];
        return bankDomains.Contains(domain, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the address may not receive an announcement because it is outside the bank: never when no domain is configured at
    /// all (Development only: the start-up check requires one elsewhere), always for any address when the configured list cleans down
    /// to nothing (a typo such as "@" accepts no address, never every address).
    /// </summary>
    public static bool IsOutsideTheBank(string address, IReadOnlyCollection<string> configuredDomains) =>
        configuredDomains.Count > 0 && !IsBankAddress(address, BankDomains(configuredDomains));

    /// <summary>The domains of <c>Account:AllowedEmailDomains</c>, cleaned of spaces and of a leading "@".</summary>
    public static IReadOnlyList<string> BankDomains(IEnumerable<string> configured) =>
        configured.Select(d => d.Trim().TrimStart('@')).Where(d => d.Length > 0).ToList();

    /// <summary>The signature the server adds after the text: the reader always knows who wrote it, and is told what the application never asks.</summary>
    public static string Footer(string authorName, string? directionName)
    {
        string name = PublicationAnnouncementService.Clean(authorName, 200, singleLine: true);
        string direction = PublicationAnnouncementService.Clean(directionName, 200, singleLine: true);
        return "\n\n--\n"
               + $"Message rédigé par {name}{(direction.Length == 0 ? "" : $" ({direction})")} et envoyé par la GED.\n"
               + "La GED ne vous demande jamais de mot de passe ni de code par e-mail.";
    }

    /// <summary>The e-mail body of an announcement: the typed text, then the signature of its author (also when a failed e-mail is queued again).</summary>
    public static string SentBody(string typedText, Employe author, string? directionName) =>
        typedText + Footer($"{author.Prenom} {author.Nom}".Trim(), directionName);

    // The domain extensions mail clients turn into links on their own. Two-letter extensions that are ordinary French words after a
    // missing space ("phrase.De plus", "il.ne", "sa.ma") are left out on purpose; the refusal names the token in any case.
    private const string LinkedExtensions =
        "com|net|org|info|biz|io|co|me|cc|tk|ru|uk|us|app|dev|pro|cloud|bank|help|secure|support|email|club|store|work|vip|icu|cfd|sbs"
        + "|xyz|online|site|top|link|click|shop|live|fr|eu|africa|ci|cm|sn|ml|bf|bj|tg|ga|cg|cd|gh|ng";

    [GeneratedRegex(
        @"(?:https?|ftp|file|smb)\s*:\s*[/\\]{2}"                                  // a web, file or share address, even glued to a word
        + @"|\b(?:javascript|vbscript|data|mailto|ms-[a-z]+):(?=\S)"                // a script, a mail or an Office scheme (as written in a link)
        + @"|www\."                                                                   // www. (even glued to a word)
        + @"|\\\\[^\s\\]"                                                            // \\server
        + @"|(?<![\d.])\d{1,3}(?:\.\d{1,3}){3}[:/]"                                   // an IP address with a port or a path (not "chapitre 4.2.1.1")
        // A bare domain (not an e-mail address): it starts a word, or follows a dot that itself starts a word (".evil.com").
        + @"|(?:(?<![a-z0-9@.-])|(?<=(?<![a-z0-9@.-])\.))[a-z0-9-]+(?:\.[a-z0-9-]+)*\.(?:" + LinkedExtensions + @")(?![a-z0-9-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LinkPattern();
}
