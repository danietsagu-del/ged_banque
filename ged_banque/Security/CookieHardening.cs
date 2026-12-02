using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;

namespace ged_banque.Security;

/// <summary>Cookie flags: Secure always (same as the request in Development only), HttpOnly, SameSite=Lax.</summary>
public static class CookieHardening
{
    public static void Apply(CookieBuilder cookie, bool development)
    {
        cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        cookie.HttpOnly = true;
        cookie.SameSite = SameSiteMode.Lax;
    }

    /// <summary>The application cookie and the two-factor cookies of Identity.</summary>
    public static IServiceCollection AddCookieHardening(this IServiceCollection services, bool development)
    {
        services.ConfigureApplicationCookie(options => Apply(options.Cookie, development));
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorUserIdScheme, options => Apply(options.Cookie, development));
        services.Configure<CookieAuthenticationOptions>(IdentityConstants.TwoFactorRememberMeScheme, options => Apply(options.Cookie, development));
        return services;
    }
}
