using Microsoft.AspNetCore.Mvc.Core.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace ged_banque.Infrastructure;

/// <summary>
/// An unsafe request without a valid anti-forgery token is still refused with 400 (nothing is exempt); this
/// filter only changes what the user sees: the French "session expired" page.
/// The generic status-code page cannot be used here: it is re-executed with the original method (POST), so the
/// anti-forgery check would reject it again and leave an empty body.
/// </summary>
public sealed class AntiforgeryFailureFilter : IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is not IAntiforgeryValidationFailedResult)
            return;

        context.Result = new ViewResult
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ViewName = "~/Views/Home/CodeStatut.cshtml",
            ViewData = new ViewDataDictionary<int>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            {
                Model = StatusCodes.Status400BadRequest
            }
        };
    }

    public void OnResultExecuted(ResultExecutedContext context)
    {
    }
}
