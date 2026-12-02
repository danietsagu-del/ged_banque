using ged_banque.Security;
using Microsoft.AspNetCore.Mvc;

namespace ged_banque.Infrastructure;

/// <summary>
/// Receives the browsers' violation reports (anonymous by nature) and logs the directive and the blocked resource, nothing else.
/// Anyone can call it, so it is bounded on every side: at most <see cref="MaxBodyBytes"/> bytes are ever read (even from a body
/// sent in chunks, whose length is not declared), one address sends at most <see cref="ReportsPerMinutePerAddress"/> reports a
/// minute, and at most <see cref="LoggedPerMinute"/> lines a minute reach the log (the others are counted, and the count is logged
/// with the next line that goes through).
/// </summary>
public static class CspReportEndpoint
{
    public const int MaxBodyBytes = 8 * 1024;
    public const int ReportsPerMinutePerAddress = 20;
    public const int LoggedPerMinute = 60;

    /// <summary>Distinct addresses counted in one minute; past it, a NEW address is refused until the minute ends (bounded memory).</summary>
    public const int MaxAddressesPerMinute = 10_000;
    private const int MaxLoggedLength = 200;

    public static IEndpointRouteBuilder MapCspReport(this IEndpointRouteBuilder app)
    {
        // One set of counters per application (each test host starts afresh), on the application's clock.
        var limits = new CspReportLimits(app.ServiceProvider.GetRequiredService<TimeProvider>());

        app.MapPost(SecurityHeadersMiddleware.CspReportPath, async (HttpContext context, ILogger<SecurityHeadersMiddleware> logger) =>
        {
            // A refusal carries a short text: an empty answer would be rendered again by the status code pages (a full page per call).
            if (context.Request.ContentLength is > MaxBodyBytes) return TooLarge();
            if (!limits.AcceptFrom(ClientAddress.Normalize(context.Connection.RemoteIpAddress)))
                return Results.Text("trop de rapports", statusCode: StatusCodes.Status429TooManyRequests);

            byte[]? body = await ReadBoundedAsync(context.Request.Body, context.RequestAborted);
            if (body is null) return TooLarge();

            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(body);
                var root = json.RootElement;
                var report = root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty("csp-report", out var inner) ? inner : root;
                if (report.ValueKind != System.Text.Json.JsonValueKind.Object) return Results.NoContent(); // not a report: ignored
                if (!limits.MayLog(out long skipped)) return Results.NoContent();

                if (skipped > 0) logger.LogWarning("{Count} CSP violation report(s) were not logged (more than {Limit} a minute).", skipped, LoggedPerMinute);
                logger.LogWarning("CSP violation: {Directive} blocked {Blocked} on {Document}",
                    Clip(report, "violated-directive"), Clip(report, "blocked-uri"), Clip(report, "document-uri", pathOnly: true));
            }
            catch (System.Text.Json.JsonException)
            {
                // A malformed report is ignored.
            }

            return Results.NoContent();
        })
        .AllowAnonymous()
        .DisableAntiforgery()
        .WithMetadata(new RequestSizeLimitAttribute(MaxBodyBytes)); // the server itself stops a longer body (Kestrel and IIS)

        return app;
    }

    private static IResult TooLarge() => Results.Text("rapport trop volumineux", statusCode: StatusCodes.Status413PayloadTooLarge);

    /// <summary>The body when it holds at most <see cref="MaxBodyBytes"/> bytes, otherwise null: never more than one byte past the limit is read.</summary>
    internal static async Task<byte[]?> ReadBoundedAsync(Stream body, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaxBodyBytes + 1];
        int total = 0;
        try
        {
            while (total < buffer.Length)
            {
                int read = await body.ReadAsync(buffer.AsMemory(total), cancellationToken);
                if (read == 0) break;
                total += read;
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null; // the server's own limit stopped the body (any other failure is the client's: it is not a size)
        }

        return total > MaxBodyBytes ? null : buffer[..total];
    }

    private static string Clip(System.Text.Json.JsonElement report, string name, bool pathOnly = false)
    {
        var value = report.TryGetProperty(name, out var property) ? property.ToString() : string.Empty;
        if (pathOnly && Uri.TryCreate(value, UriKind.Absolute, out var uri)) value = uri.AbsolutePath; // never the query string (reset links)
        return value.Length <= MaxLoggedLength ? value : value[..MaxLoggedLength];
    }
}

/// <summary>
/// The per-minute counters of <see cref="CspReportEndpoint"/>, on the application's clock: reports per address, and log lines in all.
/// The counters of a past minute are dropped as soon as a new minute starts, so the memory they take stays bounded.
/// </summary>
internal sealed class CspReportLimits(TimeProvider time)
{
    private readonly object _gate = new();
    private long _minute = -1;
    private readonly Dictionary<string, int> _perAddress = new(StringComparer.Ordinal);
    private int _logged;
    private long _notLogged;

    /// <summary>True when this address has sent fewer than <see cref="CspReportEndpoint.ReportsPerMinutePerAddress"/> reports this minute.</summary>
    public bool AcceptFrom(string address)
    {
        lock (_gate)
        {
            Roll();
            bool known = _perAddress.TryGetValue(address, out int count);
            if (count >= CspReportEndpoint.ReportsPerMinutePerAddress) return false;
            if (!known && _perAddress.Count >= CspReportEndpoint.MaxAddressesPerMinute) return false;
            _perAddress[address] = count + 1;
            return true;
        }
    }

    /// <summary>True when one more line may be logged this minute; <paramref name="skipped"/> is then the count of reports not logged before it.</summary>
    public bool MayLog(out long skipped)
    {
        lock (_gate)
        {
            Roll();
            if (_logged >= CspReportEndpoint.LoggedPerMinute)
            {
                _notLogged++;
                skipped = 0;
                return false;
            }

            _logged++;
            skipped = _notLogged;
            _notLogged = 0;
            return true;
        }
    }

    private void Roll()
    {
        long minute = time.GetUtcNow().ToUnixTimeSeconds() / 60;
        if (minute == _minute) return;
        _minute = minute;
        _perAddress.Clear();
        _logged = 0;
    }
}
