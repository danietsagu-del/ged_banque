using Microsoft.AspNetCore.StaticFiles;

namespace ged_banque.Infrastructure;

/// <summary>
/// The static files of wwwroot, with the type of the self-hosted pdf.js's ES modules pinned (.mjs, served as JavaScript so the browser
/// runs them as modules whatever the default list says). Its standard fonts (.pfb, .ttf) are already known types. No unknown type is
/// served.
/// </summary>
public static class StaticFilesSetup
{
    public static IApplicationBuilder UseAppStaticFiles(this IApplicationBuilder app)
    {
        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".mjs"] = "text/javascript";
        return app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = types });
    }
}
