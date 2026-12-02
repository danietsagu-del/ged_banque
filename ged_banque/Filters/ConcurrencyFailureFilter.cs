using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Filters;

/// <summary>A lost race on a row (optimistic concurrency) becomes a French message and a redirect, never a 500.</summary>
public sealed class ConcurrencyFailureFilter(ILogger<ConcurrencyFailureFilter> logger, ITempDataDictionaryFactory tempData) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not DbUpdateConcurrencyException) return;

        logger.LogWarning(context.Exception, "Concurrent modification refused.");
        tempData.GetTempData(context.HttpContext)["Erreur"] =
            "Cet élément vient d'être modifié par quelqu'un d'autre. Rechargez la page et recommencez.";

        string? referer = context.HttpContext.Request.Headers.Referer.ToString();
        bool local = Uri.TryCreate(referer, UriKind.Absolute, out var uri)
                     && string.Equals(uri.Host, context.HttpContext.Request.Host.Host, StringComparison.OrdinalIgnoreCase);
        context.Result = new LocalRedirectResult(local ? uri!.PathAndQuery : "/");
        context.ExceptionHandled = true;
    }
}
