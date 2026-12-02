using Microsoft.AspNetCore.Http.Metadata;

namespace ged_banque.Infrastructure;

/// <summary>The size limits of the four upload actions (a file of 100 MB plus the form around it).</summary>
public static class UploadLimits
{
    public const long RequestBytes = 105_000_000;
    public const long MultipartBytes = 104_857_600;
}

/// <summary>
/// Answers 413 with a French page BEFORE the body is read, when the declared Content-Length exceeds the limit of the
/// endpoint. (The test server does not enforce the server limits: the real 99/101 MB check is made on staging.)
/// </summary>
public sealed class RequestTooLargeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var limit = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize;
        if (limit is { } max && context.Request.ContentLength is { } length && length > max)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.WriteAsync(
                "<!doctype html><html lang=\"fr\"><head><meta charset=\"utf-8\"><title>Fichier trop volumineux</title></head>" +
                "<body><h1>Fichier trop volumineux</h1><p>Le fichier dépasse la taille maximale autorisée (100 Mo). " +
                "Réduisez-le ou découpez-le, puis recommencez.</p></body></html>");
            return;
        }

        await next(context);
    }
}
