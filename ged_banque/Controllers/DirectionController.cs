using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
    [Authorize(Roles = RoleNames.AdministrateurIT)]
    public class DirectionController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly ICurrentUser _currentUser;
        private readonly ILogger<DirectionController> _logger;

        public DirectionController(
            ApplicationDbContext context, IAuditService audit, ICurrentUser currentUser, ILogger<DirectionController> logger)
        {
            _context = context;
            _audit = audit;
            _currentUser = currentUser;
            _logger = logger;
        }

        public async Task<IActionResult> Index()
        {
            var directions = await _context.Directions.OrderBy(d => d.Nom).ToListAsync();

            return View(directions);
        }

        public IActionResult Create() => View(new DirectionViewModel());

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(DirectionViewModel vm)
        {
            bool codeExiste = await _context.Directions.AnyAsync(d => d.Code == vm.Code);
            if (codeExiste)
            {
                ModelState.AddModelError(nameof(vm.Code), "Ce code de direction existe déjà.");
            }

            if (!ModelState.IsValid) return View(vm);

            var nouvelle = new Direction { Nom = vm.Nom, Code = vm.Code };
            _context.Directions.Add(nouvelle);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                // Another administrator saved the same code between the check above and this write: the index refuses it.
                _context.Entry(nouvelle).State = EntityState.Detached;
                ModelState.AddModelError(nameof(vm.Code), "Ce code de direction existe déjà.");
                return View(vm);
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.DirectionCreated,
                vm.Code, $"Direction « {vm.Nom} » créée.");

            TempData["Message"] = "Direction créée.";
            return RedirectToAction(nameof(Index));
        }

        public async Task<IActionResult> Edit(Guid id)
        {
            var direction = await _context.Directions.FindAsync(id);
            if (direction == null) return NotFound();

            return View(new DirectionViewModel { Id = direction.Id, Nom = direction.Nom, Code = direction.Code });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(DirectionViewModel vm)
        {
            if (await _context.Directions.AnyAsync(d => d.Code == vm.Code && d.Id != vm.Id))
                ModelState.AddModelError(nameof(vm.Code), "Ce code de direction existe déjà.");

            if (!ModelState.IsValid) return View(vm);

            var direction = await _context.Directions.FindAsync(vm.Id);
            if (direction == null) return NotFound();

            string avant = $"{direction.Code} / {direction.Nom}";
            direction.Nom = vm.Nom;
            direction.Code = vm.Code;
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                ModelState.AddModelError(nameof(vm.Code), "Ce code de direction existe déjà.");
                return View(vm);
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.DirectionUpdated,
                direction.Code, $"Direction modifiée : {avant} -> {direction.Code} / {direction.Nom}.");

            TempData["Message"] = "Direction modifiée.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(Guid id)
        {
            var direction = await _context.Directions.FindAsync(id);
            if (direction == null) return NotFound();

            int ownedDocuments = await _context.Documents.CountAsync(d => d.DirectionId == id);
            // Documents restricted to this direction (the join table): without this check the restriction rows
            // would silently disappear and the documents would become visible to nobody.
            int restrictedDocuments = await _context.Documents.CountAsync(d => d.DirectionsAutorisees.Any(a => a.Id == id));
            int employees = await _context.Employes.CountAsync(e => e.DirectionId == id);

            if (ownedDocuments + restrictedDocuments + employees > 0)
            {
                var reasons = new List<string>();
                if (ownedDocuments > 0) reasons.Add($"{ownedDocuments} document(s) lui appartiennent");
                if (restrictedDocuments > 0) reasons.Add($"{restrictedDocuments} document(s) sont réservés à cette direction");
                if (employees > 0) reasons.Add($"{employees} employé(s) y sont rattachés");

                TempData["Erreur"] = "Impossible de supprimer cette direction : " + string.Join(", ", reasons) + ".";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                _context.Directions.Remove(direction);
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsConstraintViolation(ex))
            {
                // Something referenced the direction between the check and the delete (or in a table not checked above).
                _logger.LogWarning(ex, "Direction {Code} could not be deleted: a constraint blocks it.", direction.Code);
                TempData["Erreur"] = "Impossible de supprimer cette direction : des données y sont encore rattachées.";
                return RedirectToAction(nameof(Index));
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.DirectionDeleted,
                direction.Code, $"Direction « {direction.Nom} » supprimée.");

            TempData["Message"] = "Direction supprimée.";
            return RedirectToAction(nameof(Index));
        }
    }
}
