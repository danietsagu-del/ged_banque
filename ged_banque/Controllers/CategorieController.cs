using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Services;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
    // Class level: who may call ParType (the publication form loads the categories of a type). Every management action
    // adds its own administrators-only attribute, and both attributes must be satisfied.
    [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
    public class CategorieController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly ICurrentUser _currentUser;
        private readonly ILogger<CategorieController> _logger;

        public CategorieController(
            ApplicationDbContext context, IAuditService audit, ICurrentUser currentUser, ILogger<CategorieController> logger)
        {
            _context = context;
            _audit = audit;
            _currentUser = currentUser;
            _logger = logger;
        }

        [Authorize(Roles = RoleNames.AdministrateurIT)] // Q9: managing categories is for administrators only
        public async Task<IActionResult> Index()
        {
            var categories = await _context.Categories
                .Include(c => c.TypeDocument)
                .OrderBy(c => c.TypeDocument.Nom)
                .ThenBy(c => c.Nom)
                .ToListAsync();
            return View(categories);
        }

        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Create()
        {
            return View(await ConstruireViewModel(new CategorieViewModel()));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Create(CategorieViewModel vm)
        {
            if (await NomDejaUtiliseAsync(vm.Nom, vm.TypeDocumentId, null))
                ModelState.AddModelError(nameof(vm.Nom), "Cette catégorie existe déjà pour ce type de document.");

            if (!await _context.TypesDocument.AnyAsync(t => t.Id == vm.TypeDocumentId))
                ModelState.AddModelError(nameof(vm.TypeDocumentId), "Type de document invalide.");

            if (!ModelState.IsValid)
                return View(await ConstruireViewModel(vm));

            var nouvelle = new Categorie
            {
                Nom = vm.Nom.Trim(),
                Description = vm.Description ?? string.Empty,
                TypeDocumentId = vm.TypeDocumentId
            };
            _context.Categories.Add(nouvelle);
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                // The same category was saved between the check above and this write: the unique index refuses it.
                _context.Entry(nouvelle).State = EntityState.Detached;
                ModelState.AddModelError(nameof(vm.Nom), "Cette catégorie existe déjà pour ce type de document.");
                return View(await ConstruireViewModel(vm));
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.CategoryCreated,
                vm.Nom.Trim(), $"Catégorie « {vm.Nom.Trim()} » créée.");

            TempData["Message"] = "Catégorie créée.";
            return RedirectToAction(nameof(Index));
        }

        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Edit(Guid id)
        {
            var categorie = await _context.Categories
                .Include(c => c.TypeDocument)
                .FirstOrDefaultAsync(c => c.Id == id);
            if (categorie == null) return NotFound();

            return View(new CategorieViewModel
            {
                Id = categorie.Id,
                Nom = categorie.Nom,
                Description = categorie.Description,
                TypeDocumentId = categorie.TypeDocumentId,
                TypeNomAffiche = categorie.TypeDocument.Nom
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Edit(CategorieViewModel vm)
        {
            var categorie = await _context.Categories
                .Include(c => c.TypeDocument)
                .FirstOrDefaultAsync(c => c.Id == vm.Id);
            if (categorie == null) return NotFound();
             
            vm.TypeDocumentId = categorie.TypeDocumentId;
            vm.TypeNomAffiche = categorie.TypeDocument.Nom;

            if (await NomDejaUtiliseAsync(vm.Nom, categorie.TypeDocumentId, categorie.Id))
                ModelState.AddModelError(nameof(vm.Nom), "Cette catégorie existe déjà pour ce type de document.");

            if (!ModelState.IsValid)
                return View(vm);

            categorie.Nom = vm.Nom.Trim();
            categorie.Description = vm.Description ?? string.Empty;
            try
            {
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                ModelState.AddModelError(nameof(vm.Nom), "Cette catégorie existe déjà pour ce type de document.");
                return View(vm);
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.CategoryUpdated,
                categorie.Nom, $"Catégorie « {categorie.Nom} » modifiée.");

            TempData["Message"] = "Catégorie modifiée.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Delete(Guid id)
        {
            var categorie = await _context.Categories.FindAsync(id);
            if (categorie == null) return NotFound();

            bool utilisee = await _context.Documents.AnyAsync(d => d.CategorieId == id);
            if (utilisee)
            {
                TempData["Erreur"] = "Impossible de supprimer : des documents utilisent encore cette catégorie.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                _context.Categories.Remove(categorie);
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsConstraintViolation(ex))
            {
                _logger.LogWarning(ex, "Category {Name} could not be deleted: a constraint blocks it.", categorie.Nom);
                TempData["Erreur"] = "Impossible de supprimer cette catégorie : des données y sont encore rattachées.";
                return RedirectToAction(nameof(Index));
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.CategoryDeleted,
                categorie.Nom, $"Catégorie « {categorie.Nom} » supprimée.");

            TempData["Message"] = "Catégorie supprimée.";
            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        public async Task<IActionResult> ParType(Guid typeDocumentId)
        {
            var categories = await _context.Categories
                .Where(c => c.TypeDocumentId == typeDocumentId)
                .OrderBy(c => c.Nom)
                .Select(c => new { id = c.Id, nom = c.Nom })
                .ToListAsync();

            return Json(categories);
        }


        private async Task<CategorieViewModel> ConstruireViewModel(CategorieViewModel vm)
        {
            vm.TypesDisponibles = await _context.TypesDocument.OrderBy(t => t.Nom).ToListAsync();
            return vm;
        }

        private async Task<bool> NomDejaUtiliseAsync(string nom, Guid typeDocumentId, Guid? idExclu)
        {
            string nomNormalise = nom.Trim();
            return await _context.Categories.AnyAsync(c =>
                c.TypeDocumentId == typeDocumentId
                && c.Nom == nomNormalise
                && (!idExclu.HasValue || c.Id != idExclu.Value));
        }
    }
}
