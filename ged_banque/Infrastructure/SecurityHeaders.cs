using System.Security.Cryptography;
using ged_banque.Options;
using Microsoft.Extensions.Options;

namespace ged_banque.Infrastructure;

/// <summary>
/// Security headers on EVERY response (pages, static files, downloads, errors, health), plus the Content-Security-Policy on
/// HTML responses only. They are written when the response starts, so that a later middleware or the exception handler
/// cannot drop them.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<SecurityOptions> options)
{
    public const string CspReportPath = "/csp-report";
    public const string NonceItemKey = "ged.csp-nonce";

    // Nothing in the application needs these browser features.
    private const string PermissionsPolicy =
        "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";

    public static string BuildPolicy(string nonce) =>
        "default-src 'self'; " +
        $"script-src 'self' 'nonce-{nonce}'; " +
        "style-src 'self' 'unsafe-inline'; " + // inline style attributes are still used by the views
        "img-src 'self' data:; " +             // data: for the QR code of the second factor
        "worker-src 'self'; " +                // the pdf.js worker of the document viewer (never blob: nor eval)
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'; " +
        $"report-uri {CspReportPath}";

    public Task InvokeAsync(HttpContext context)
    {
        // One nonce per response: the views may read it (HttpContext.Items) to mark a script they really need inline.
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Items[NonceItemKey] = nonce;

        context.Response.OnStarting(() =>
        {
            var response = context.Response;
            var headers = response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Referrer-Policy"] = "same-origin";
            headers["Permissions-Policy"] = PermissionsPolicy;
            headers["X-Frame-Options"] = "SAMEORIGIN"; // the PDF preview is framed by the application itself

            // Only HTML documents can run scripts: files, JSON and images do not carry a CSP.
            var mode = options.Value.ContentSecurityPolicy;
            if (mode != ContentSecurityPolicyMode.Off
                && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true)
            {
                var name = mode == ContentSecurityPolicyMode.Enforce ? "Content-Security-Policy" : "Content-Security-Policy-Report-Only";
                headers[name] = BuildPolicy(nonce);
            }

            return Task.CompletedTask;
        });

        return next(context);
    }
}
