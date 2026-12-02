using ged_banque.Models;
using ged_banque.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;

namespace ged_banque.Controllers
{
    [Authorize]
    public class HomeController : Controller
    {
        // The former welcome page was a template leftover: the logo leads to the document list.
        public IActionResult Index() => RedirectToAction("Index", "Documents");

        [AllowAnonymous]
        [IgnoreAntiforgeryToken] // the status-code pages replay the request with its own method (a POST): read-only pages, nothing to protect
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        [AllowDuringForcedChange]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }

        // Page d'erreur conviviale par code de statut, invoquée par UseStatusCodePagesWithReExecute.
        [AllowAnonymous]
        [IgnoreAntiforgeryToken] // the status-code pages replay the request with its own method (a POST): read-only pages, nothing to protect
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        [AllowDuringForcedChange]
        public IActionResult CodeStatut(int code)
        {
            return View(code);
        }
    }
}
