using ged_banque.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
    // The two historical spaces used to be served by their own controllers (/Procedures, /NotesDeService).
    // Every space is now served by EspaceController at /espace/{slug}; these addresses are kept alive with a
    // permanent redirect, so bookmarks and old links keep working. The type is found by its reference code, never
    // by its name (an administrator may rename it).
    [Authorize]
    public abstract class LegacySpaceRedirectController(ApplicationDbContext context, string codeReference) : Controller
    {
        [HttpGet]
        public async Task<IActionResult> Redirection(string? path)
        {
            var slug = await context.TypesDocument.AsNoTracking()
                .Where(t => t.CodeReference == codeReference && t.EstEspaceDedie)
                .Select(t => t.Slug)
                .FirstOrDefaultAsync();

            if (slug == null) return NotFound();

            var target = $"/espace/{slug}" + (string.IsNullOrEmpty(path) ? string.Empty : "/" + path) + Request.QueryString;
            return RedirectPermanent(target);
        }
    }

    [Route("Procedures/{**path}")]
    public class ProceduresController(ApplicationDbContext context) : LegacySpaceRedirectController(context, "PRO");

    [Route("NotesDeService/{**path}")]
    public class NotesDeServiceController(ApplicationDbContext context) : LegacySpaceRedirectController(context, "NSE");
}
