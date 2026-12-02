using Microsoft.Net.Http.Headers;

namespace ged_banque.Security;

/// <summary>
/// When a read of a stored file opens a new audit line. A request that starts a read always does. A follow-up (a resume, a
/// media player, a PDF viewer fetching pages) is covered by an identical line of the same person written less than
/// <see cref="Window"/> ago, and opens a line otherwise: skipping the first bytes of a file never keeps a read out of the
/// journal (see <c>Services/ReadAuditRecorder</c>).
/// </summary>
public static class ReadAudit
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A follow-up is exactly ONE byte range that starts after byte 0, with no If-Range. Everything else starts a read: no Range,
    /// a range from byte 0, a suffix range, several ranges, and every form the server ignores and answers with the whole file
    /// (malformed, another unit, several headers, an If-Range that does not match). The header is parsed by the same parser as
    /// ASP.NET's own range handling, so the two can never read one header differently.
    /// </summary>
    public static bool StartsANewRead(string? range, string? ifRange = null)
    {
        if (string.IsNullOrEmpty(range) || !string.IsNullOrEmpty(ifRange)) return true;
        if (!RangeHeaderValue.TryParse(range, out var parsed)) return true;
        if (!parsed.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || parsed.Ranges.Count != 1) return true;

        long? from = parsed.Ranges.First().From;
        return from is null or 0;
    }
}
