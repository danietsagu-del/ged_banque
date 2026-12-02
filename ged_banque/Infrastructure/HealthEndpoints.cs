using System.Net;
using ged_banque.Security;

namespace ged_banque.Infrastructure;

/// <summary>
/// /sante/vivant: the process answers (anonymous, no dependency, no detail). /sante/pret: the application can really work
/// (see <see cref="ReadinessChecks"/>). Unhealthy = 503 with the NAME of the failing checks, never a detail. The readiness
/// answer is only given to the loopback and to the internal networks (<c>Security:AdminAllowedNetworks</c>): to anyone
/// else the page does not exist.
/// </summary>
public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/sante/vivant", () => Results.Text("vivant")).AllowAnonymous();

        app.MapGet("/sante/pret", async (HttpContext context) =>
        {
            var address = context.Connection.RemoteIpAddress;
            bool allowed = (address is not null && IPAddress.IsLoopback(address))
                           || context.RequestServices.GetRequiredService<IAdminNetworkPolicy>().IsAllowed(address);
            if (!allowed) return Results.NotFound();

            var failures = await context.RequestServices.GetRequiredService<ReadinessChecks>().RunAsync(context.RequestAborted);

            return failures.Count == 0
                ? Results.Text("pret")
                : Results.Text("indisponible : " + string.Join(", ", failures), statusCode: StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous();

        return app;
    }
}
