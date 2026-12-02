using Microsoft.AspNetCore.Mvc;

namespace ged_banque.Security;

/// <summary>
/// The ONE way a stored file leaves the application (plan 1.11 / 2.4). The file is always streamed (never loaded into memory),
/// range requests are accepted, and the Content-Disposition is decided here: a download is an attachment under a readable, cleaned
/// name; a display is inline WITHOUT a name (nothing for the browser to save under). The nosniff and no-store headers are added to
/// every response by the security-headers middleware. Only PDF and images are ever displayed: the callers check the type first.
/// </summary>
public static class ServedFile
{
    /// <summary>The only types ever displayed inline. Any other file leaves the application as a download, if at all.</summary>
    public static bool IsDisplayable(string contentType) =>
        contentType == "application/pdf" || contentType.StartsWith("image/", StringComparison.Ordinal);

    public static FileStreamResult Download(Stream content, string contentType, string fileName) =>
        new(content, contentType) { FileDownloadName = fileName, EnableRangeProcessing = true };

    public static FileStreamResult Display(ControllerBase controller, Stream content, string contentType)
    {
        string served = DisplayedType(contentType, controller.Request.Headers["Sec-Fetch-Dest"]);
        if (served == contentType) controller.Response.Headers.ContentDisposition = "inline";
        controller.Response.Headers.Append("Vary", "Sec-Fetch-Dest"); // two answers for one address: never mixed by a cache
        return new FileStreamResult(content, served) { EnableRangeProcessing = true };
    }

    /// <summary>
    /// The type a displayed file is served with. The page's own PDF viewer fetches the bytes from a script (the browser sets
    /// Sec-Fetch-Dest: empty, which a page cannot forge): it gets them as plain bytes and without Content-Disposition, because a
    /// browser may otherwise hand the answer to its own viewer instead of the script (seen with Chromium 157: the script then receives
    /// an empty 204). A navigation or a frame still gets the real type and "inline", so the address opened directly never turns into a
    /// download.
    /// </summary>
    public static string DisplayedType(string contentType, string? fetchDestination) =>
        contentType == "application/pdf" && fetchDestination == "empty" ? "application/octet-stream" : contentType;
}
