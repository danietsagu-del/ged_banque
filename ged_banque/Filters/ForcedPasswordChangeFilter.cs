using ged_banque.Security;
using ged_banque.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ged_banque.Filters;

/// <summary>
/// While <c>MustChangePassword</c> is set (read from the DATABASE, never from the cookie), a signed-in user can only
/// reach the actions marked <see cref="AllowDuringForcedChangeAttribute"/>. Other pages redirect to the change page;
/// scripted (AJAX) calls get 403 so that the page script can reload and land on that page.
/// </summary>
public sealed class ForcedPasswordChangeFilter(ICurrentUser currentUser) : IAsyncAuthorizationFilter
{
    public const string ChangePasswordPath = "/Account/ChangePassword";

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.HttpContext.User.Identity?.IsAuthenticated != true) return;
        if (context.ActionDescriptor.EndpointMetadata.OfType<AllowDuringForcedChangeAttribute>().Any()) return;
        if (!await currentUser.MustChangePasswordAsync()) return;

        bool scripted = context.HttpContext.Request.Headers.XRequestedWith == "XMLHttpRequest";
        context.Result = scripted ? new StatusCodeResult(StatusCodes.Status403Forbidden) : new RedirectResult(ChangePasswordPath);
    }
}
