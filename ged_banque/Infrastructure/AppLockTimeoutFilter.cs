using ged_banque.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace ged_banque.Infrastructure;

/// <summary>
/// When an application lock times out (an identical operation is running) the user gets the French
/// "operation in progress, try again in a moment" page with status 409, never a 500.
/// </summary>
public sealed class AppLockTimeoutFilter(ILogger<AppLockTimeoutFilter> logger) : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AppLockTimeoutException timeout)
            return;

        logger.LogWarning("Application lock {Resource} timed out; the user is asked to retry.", timeout.Resource);

        context.Result = new ViewResult
        {
            StatusCode = StatusCodes.Status409Conflict,
            ViewName = "~/Views/Home/CodeStatut.cshtml",
            ViewData = new ViewDataDictionary<int>(new EmptyModelMetadataProvider(), new ModelStateDictionary())
            {
                Model = StatusCodes.Status409Conflict
            }
        };
        context.ExceptionHandled = true;
    }
}
