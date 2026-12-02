using ged_banque.Options;
using ged_banque.Security;
using ged_banque.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace ged_banque.Filters;

/// <summary>
/// An administrator, or a human-resources account, without a second factor (new, promoted, or after a reset) reaches
/// nothing but the enrolment page.
/// Both the role and <c>TwoFactorEnabled</c> are read from the DATABASE. The password change comes first (its filter
/// runs before this one).
/// </summary>
public sealed class MfaEnrollmentFilter(ICurrentUser currentUser, IOptions<SecurityOptions> security) : IAsyncAuthorizationFilter
{
    public const string EnrollPath = "/Account/EnrollMfa";

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (!security.Value.AdminMfaRequired && !security.Value.HumanResourcesMfaRequired) return;
        if (context.HttpContext.User.Identity?.IsAuthenticated != true) return;

        var metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<AllowDuringMfaEnrollmentAttribute>().Any() || metadata.OfType<AllowDuringForcedChangeAttribute>().Any()) return;

        var subject = await currentUser.GetSubjectAsync();
        bool required = subject is not null
                        && ((subject.IsAdmin && security.Value.AdminMfaRequired)
                            || (subject.IsHumanResources && security.Value.HumanResourcesMfaRequired));
        if (!required || await currentUser.TwoFactorEnabledAsync()) return;

        bool scripted = context.HttpContext.Request.Headers.XRequestedWith == "XMLHttpRequest";
        context.Result = scripted ? new StatusCodeResult(StatusCodes.Status403Forbidden) : new RedirectResult(EnrollPath);
    }
}
