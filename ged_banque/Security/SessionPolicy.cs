using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Security;

/// <summary>Session lifetime: 30 minutes sliding, and an absolute ceiling of 10 hours from the sign-in.</summary>
public static class SessionPolicy
{
    public static readonly TimeSpan Sliding = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan AbsoluteMaximum = TimeSpan.FromHours(10);
    public static readonly TimeSpan StampValidationInterval = TimeSpan.FromMinutes(1);
    public const string StartKey = "ged.session-start";

    public static void Configure(CookieAuthenticationOptions options)
    {
        options.ExpireTimeSpan = Sliding;
        options.SlidingExpiration = true;

        options.Events.OnSigningIn = context =>
        {
            // TryAdd: a refresh of the sign-in (new password, MFA) keeps the ORIGINAL start time.
            var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
            context.Properties.Items.TryAdd(StartKey, now.ToString("O"));
            return Task.CompletedTask;
        };

        options.Events.OnValidatePrincipal = async context =>
        {
            var now = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
            if (!context.Properties.Items.TryGetValue(StartKey, out var start)
                || !DateTimeOffset.TryParse(start, out var started)
                || now - started > AbsoluteMaximum)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                return;
            }

            await SecurityStampValidator.ValidatePrincipalAsync(context);
        };
    }
}
