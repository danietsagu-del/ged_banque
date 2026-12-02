using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Security;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{

    [Authorize]
    public class GuideUtilisationController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IStockageFichiers _stockage;
        private readonly ICurrentUser _currentUser;

        public GuideUtilisationController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IStockageFichiers stockage, ICurrentUser currentUser)
        {
            _context = context;
            _userManager = userManager;
            _stockage = stockage;
            _currentUser = currentUser;
        }


        public async Task<IActionResult> Index()
        {
            var guide = await _context.GuidesUtilisation
                .Include(g => g.PubliePar)
                .OrderByDescending(g => g.DateDerniereMAJ ?? g.DateCreation)
                .FirstOrDefaultAsync();

            return View(guide);
        }


        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Gerer()
        {
            var guide = await _context.GuidesUtilisation.FirstOrDefaultAsync();

            var vm = new GuideUtilisationViewModel
            {
                Id = guide?.Id ?? Guid.Empty,
                Titre = guide?.Titre ?? "Guide d'utilisation de la GED",
                Description = guide?.Description ?? string.Empty,
                NomFichierActuel = guide?.NomFichierOriginal
            };

            return View(vm);
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        [RequestSizeLimit(ged_banque.Infrastructure.UploadLimits.RequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = ged_banque.Infrastructure.UploadLimits.MultipartBytes)]
        public async Task<IActionResult> Gerer(GuideUtilisationViewModel vm)
        {
            var guideExistant = await _context.GuidesUtilisation.FirstOrDefaultAsync();

            if (guideExistant == null && (vm.Fichier == null || vm.Fichier.Length == 0))
            {
                ModelState.AddModelError(nameof(vm.Fichier), "Un fichier est obligatoire pour la première publication du guide.");
            }

            if (vm.Fichier != null && vm.Fichier.Length > 0 && ModelState.IsValid
                && await HttpContext.RequestServices.GetRequiredService<ged_banque.Services.IUploadGate>().CheckAsync(vm.Fichier, null) is { } refus)
            {
                ModelState.AddModelError(nameof(vm.Fichier), refus);
            }

            if (!ModelState.IsValid)
            {
                vm.NomFichierActuel = guideExistant?.NomFichierOriginal;
                return View(vm);
            }

            var employeCourant = await RecupererEmployeCourantAsync();
            if (employeCourant == null) return Forbid();

            if (guideExistant == null)
            {
                string cheminNouveau = await _stockage.EnregistrerAsync(vm.Fichier!, EspaceStockage.Documents, "GuideUtilisation");
                var nouveau = new GuideUtilisation
                {
                    Titre = vm.Titre,
                    Description = vm.Description,
                    CheminFichier = cheminNouveau,
                    NomFichierOriginal = ged_banque.Security.FileContentValidator.DisplayName(vm.Fichier!.FileName),
                    PublieParId = employeCourant.Id
                };
                _context.GuidesUtilisation.Add(nouveau);
                try
                {
                    await _context.SaveChangesAsync();
                }
                catch
                {
                    // The row was refused: the file just written must not stay behind, nor the row in the tracker.
                    _context.Entry(nouveau).State = EntityState.Detached;
                    _stockage.Supprimer(cheminNouveau);
                    throw;
                }

                TempData["Message"] = "Guide d'utilisation publié.";
            }
            else
            {
                guideExistant.Titre = vm.Titre;
                guideExistant.Description = vm.Description;
                guideExistant.PublieParId = employeCourant.Id;

                string? ancienChemin = null;
                string? cheminNouveau = null;
                if (vm.Fichier != null && vm.Fichier.Length > 0)
                {
                    ancienChemin = guideExistant.CheminFichier;
                    cheminNouveau = await _stockage.EnregistrerAsync(vm.Fichier, EspaceStockage.Documents, "GuideUtilisation");
                    guideExistant.CheminFichier = cheminNouveau;
                    guideExistant.NomFichierOriginal = ged_banque.Security.FileContentValidator.DisplayName(vm.Fichier.FileName);
                }

                try
                {
                    await _context.SaveChangesAsync();
                }
                catch
                {
                    // The row keeps pointing at the previous file: the new one is removed, never left as an orphan.
                    if (cheminNouveau != null) _stockage.Supprimer(cheminNouveau);
                    throw;
                }

                // The guide has no version history: once the new file is saved and recorded, the superseded one is deleted
                // explicitly (and only from the guide folder), instead of staying on the share unreferenced.
                if (ancienChemin != null && cheminNouveau != null && !string.Equals(ancienChemin, cheminNouveau, StringComparison.OrdinalIgnoreCase)
                    && ancienChemin.Replace('\\', '/').StartsWith(EspaceStockage.Documents + "/GuideUtilisation/", StringComparison.OrdinalIgnoreCase))
                {
                    _stockage.Supprimer(ancienChemin);
                }

                TempData["Message"] = "Guide d'utilisation mis à jour.";
            }

            return RedirectToAction(nameof(Index));
        }


        public async Task<IActionResult> Telecharger()
        {
            var guide = await _context.GuidesUtilisation.FirstOrDefaultAsync();
            if (guide == null || !_stockage.Existe(guide.CheminFichier)) return NotFound();

            return ServedFile.Download(_stockage.OuvrirLecture(guide.CheminFichier), ObtenirTypeMime(guide.CheminFichier), ged_banque.Security.FileContentValidator.DisplayName(guide.NomFichierOriginal));
        }


        public async Task<IActionResult> Previsualiser()
        {
            var guide = await _context.GuidesUtilisation.FirstOrDefaultAsync();
            if (guide == null) return NotFound();

            string typeMime = ObtenirTypeMime(guide.CheminFichier);
            bool previsualisable = typeMime == "application/pdf" || typeMime.StartsWith("image/");

            if (!previsualisable)
            {
                return await Telecharger();
            }

            var vm = new PrevisualisationGuideViewModel
            {
                GuideId = guide.Id,
                Titre = guide.Titre,
                EstImage = typeMime.StartsWith("image/")
            };

            return View(vm);
        }


        public async Task<IActionResult> PrevisualiserFlux()
        {
            var guide = await _context.GuidesUtilisation.FirstOrDefaultAsync();
            if (guide == null || !_stockage.Existe(guide.CheminFichier)) return NotFound();

            string typeMime = ObtenirTypeMime(guide.CheminFichier);

            return ServedFile.Display(this, _stockage.OuvrirLecture(guide.CheminFichier), typeMime);
        }


        private static string ObtenirTypeMime(string cheminFichier)
        {
            string extension = Path.GetExtension(cheminFichier).ToLowerInvariant();
            return extension switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif",
                ".doc" => "application/msword",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                _ => "application/octet-stream"
            };
        }

        private Task<Employe?> RecupererEmployeCourantAsync() => _currentUser.GetEmployeAsync();
    }
}
