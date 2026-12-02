using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
  
    [Authorize(Roles = RoleNames.AdministrateurIT)]
    public class AuditLogController : Controller
    {
        private readonly ApplicationDbContext _context;

        public AuditLogController(ApplicationDbContext context)
        {
            _context = context;
        }

   
        public async Task<IActionResult> Index(AuditLogFiltresViewModel filtres)
        {
            IQueryable<Models.AuditLog> requete = _context.AuditLogs;

            if (filtres.TypeAction.HasValue)
                requete = requete.Where(a => a.TypeAction == filtres.TypeAction.Value);

            if (filtres.Resultat.HasValue)
                requete = requete.Where(a => a.Resultat == filtres.Resultat.Value);

            if (!string.IsNullOrWhiteSpace(filtres.Acteur))
                requete = requete.Where(a => a.Acteur.Contains(filtres.Acteur));

            if (!string.IsNullOrWhiteSpace(filtres.Cible))
                requete = requete.Where(a => a.Cible.Contains(filtres.Cible));

            // Bounds on the column itself (from midnight of the first day to midnight of the day after the last): an index on DateHeure can serve them,
            // which a comparison on DateHeure.Date prevents.
            // "Du" alone means that day only (see DateRangeFilter).
            var (from, before) = DateRangeFilter.Resolve(filtres.DateDebut, filtres.DateFin);
            if (from.HasValue) requete = requete.Where(a => a.DateHeure >= from.Value);
            if (before.HasValue) requete = requete.Where(a => a.DateHeure < before.Value);

            var entrees = await requete
                .OrderByDescending(a => a.DateHeure)
                .Take(500) 
                .Select(a => new AuditLogItemViewModel
                {
                    DateHeure = a.DateHeure,
                    Acteur = a.Acteur,
                    TypeAction = a.TypeAction,
                    Cible = a.Cible,
                    DocumentId = a.DocumentId,
                    Details = a.Details,
                    Resultat = a.Resultat
                })
                .ToListAsync();

            ViewData["Filtres"] = filtres;
            ViewData["NombreTotal"] = await _context.AuditLogs.CountAsync();

            return View(entrees);
        }
    }
}
