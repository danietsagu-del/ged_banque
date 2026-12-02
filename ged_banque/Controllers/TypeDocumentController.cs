using System.Globalization;
using System.Text;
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
    [Authorize(Roles = RoleNames.AdministrateurIT)] // Q4: document types are managed by administrators only
    public class TypeDocumentController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IAuditService _audit;
        private readonly ICurrentUser _currentUser;
        private readonly ILogger<TypeDocumentController> _logger;

        public TypeDocumentController(
            ApplicationDbContext context, IAuditService audit, ICurrentUser currentUser, ILogger<TypeDocumentController> logger)
        {
            _context = context;
            _audit = audit;
            _currentUser = currentUser;
            _logger = logger;
        }

        public async Task<IActionResult> Index()
        {
            var types = await _context.TypesDocument
                .OrderBy(t => t.Nom)
                .ToListAsync();
            return View(types);
        }

        public IActionResult Create() => View(new TypeDocumentViewModel());

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(TypeDocumentViewModel vm)
        {
            if (!ModelState.IsValid) return View(vm);

            string code = NormaliserCode(vm.CodeReference);
            if (await _context.TypesDocument.AnyAsync(t => t.CodeReference == code))
            {
                ModelState.AddModelError(nameof(vm.CodeReference), "Ce code de référence est déjà utilisé par un autre type.");
                return View(vm);
            }

            var type = new TypeDocument
            {
                Nom = vm.Nom,
                Description = vm.Description ?? string.Empty,
                CodeReference = code,
                EstEspaceDedie = vm.EstEspaceDedie,
                ManagedByHumanResources = vm.ManagedByHumanResources,
                LibellePluriel = Vide(vm.LibellePluriel),
                LibelleCreation = Vide(vm.LibelleCreation),
                Icone = Vide(vm.Icone) ?? "bi-folder"
            };
            type.Slug = await GenererSlugUniqueAsync(vm.Nom, null);

            _context.TypesDocument.Add(type);
            try { await _context.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                ModelState.AddModelError(nameof(vm.Nom), "Un type de document porte déjà ce nom ou ce code.");
                return View(vm);
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.DocumentTypeCreated,
                type.CodeReference, $"Type de document « {type.Nom} » créé.");

            TempData["Message"] = type.EstEspaceDedie
                ? $"Type de document créé. Son espace est accessible dans le menu, à l'adresse /espace/{type.Slug}."
                : "Type de document créé.";
            return RedirectToAction(nameof(Index));
        }

        public async Task<IActionResult> Edit(Guid id)
        {
            var type = await _context.TypesDocument.FindAsync(id);
            if (type == null) return NotFound();

            return View(new TypeDocumentViewModel
            {
                Id = type.Id,
                Nom = type.Nom,
                Description = type.Description,
                CodeReference = type.CodeReference,
                EstEspaceDedie = type.EstEspaceDedie,
                ManagedByHumanResources = type.ManagedByHumanResources,
                LibellePluriel = type.LibellePluriel,
                LibelleCreation = type.LibelleCreation,
                Icone = type.Icone,
                Slug = type.Slug
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(TypeDocumentViewModel vm)
        {
            if (!ModelState.IsValid) return View(vm);

            var type = await _context.TypesDocument.FindAsync(vm.Id);
            if (type == null) return NotFound();

            // The reference code is part of every document reference: it cannot change once a document exists.
            if (!string.Equals(type.CodeReference, NormaliserCode(vm.CodeReference), StringComparison.Ordinal)
                && await _context.Documents.AnyAsync(d => d.TypeDocumentId == type.Id))
            {
                ModelState.AddModelError(nameof(vm.CodeReference), "Le code de référence ne peut plus être modifié : des documents existent déjà pour ce type.");
                return View(vm);
            }

            string code = NormaliserCode(vm.CodeReference);
            bool codePris = await _context.TypesDocument.AnyAsync(t => t.CodeReference == code && t.Id != type.Id);
            if (codePris)
            {
                ModelState.AddModelError(nameof(vm.CodeReference), "Ce code de référence est déjà utilisé par un autre type.");
                return View(vm);
            }

            // Le slug ne change que si le nom change : les adresses déjà partagées et les
            // favoris des utilisateurs restent valides tant que le nom est stable.
            if (!string.Equals(type.Nom, vm.Nom, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(type.Slug))
                type.Slug = await GenererSlugUniqueAsync(vm.Nom, type.Id);

            type.Nom = vm.Nom;
            type.Description = vm.Description ?? string.Empty;
            type.CodeReference = code;
            type.EstEspaceDedie = vm.EstEspaceDedie;
            type.ManagedByHumanResources = vm.ManagedByHumanResources;
            try { await _context.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (DatabaseErrors.IsUniqueViolation(ex))
            {
                ModelState.AddModelError(nameof(vm.Nom), "Un type de document porte déjà ce nom ou ce code.");
                return View(vm);
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.DocumentTypeUpdated,
                type.CodeReference, $"Type de document « {type.Nom} » modifié.");

            TempData["Message"] = "Type de document modifié.";
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(Guid id)
        {
            var type = await _context.TypesDocument.FindAsync(id);
            if (type == null) return NotFound();

            int documents = await _context.Documents.CountAsync(d => d.TypeDocumentId == id);
            int categories = await _context.Categories.CountAsync(c => c.TypeDocumentId == id);
            if (documents > 0 || categories > 0)
            {
                var reasons = new List<string>();
                if (documents > 0) reasons.Add($"{documents} document(s) utilisent ce type");
                if (categories > 0) reasons.Add($"{categories} catégorie(s) lui sont rattachées");

                TempData["Erreur"] = "Impossible de supprimer ce type de document : " + string.Join(", ", reasons) + ".";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                _context.TypesDocument.Remove(type);
                await _context.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (DatabaseErrors.IsConstraintViolation(ex))
            {
                _logger.LogWarning(ex, "Document type {Code} could not be deleted: a constraint blocks it.", type.CodeReference);
                TempData["Erreur"] = "Impossible de supprimer ce type de document : des données y sont encore rattachées.";
                return RedirectToAction(nameof(Index));
            }

            await _audit.JournaliserAsync(await _currentUser.GetEmployeAsync(), TypeActionAudit.DocumentTypeDeleted,
                type.CodeReference, $"Type de document « {type.Nom} » supprimé.");

            TempData["Message"] = "Type de document supprimé.";
            return RedirectToAction(nameof(Index));
        }

        private static string NormaliserCode(string code) => code.Trim().ToUpperInvariant();

        private static string? Vide(string? valeur) =>
            string.IsNullOrWhiteSpace(valeur) ? null : valeur.Trim();

        // Adresse de l'espace dérivée du nom : « Contrat de prêt » -> « contrat-de-pret ».
        // Un suffixe numérique est ajouté si le slug est déjà pris, l'unicité étant
        // garantie par un index en base.
        private async Task<string> GenererSlugUniqueAsync(string nom, Guid? idExclu)
        {
            string racine = ConstruireSlug(nom);
            string candidat = racine;
            int suffixe = 1;

            while (await _context.TypesDocument
                       .AnyAsync(t => t.Slug == candidat && (idExclu == null || t.Id != idExclu)))
            {
                suffixe++;
                candidat = $"{racine}-{suffixe}";
            }

            return candidat;
        }

        private static string ConstruireSlug(string nom)
        {
            string sansAccents = new string(nom.Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                .ToArray());

            var construction = new StringBuilder();
            foreach (char c in sansAccents.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) && c < 128) construction.Append(c);
                else if (construction.Length > 0 && construction[^1] != '-') construction.Append('-');
            }

            string slug = construction.ToString().Trim('-');
            if (slug.Length > 80) slug = slug[..80].Trim('-');
            return slug.Length == 0 ? "espace" : slug;
        }
    }
}
