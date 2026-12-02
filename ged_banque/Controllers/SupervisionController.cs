using ged_banque.Options;
using Microsoft.Extensions.Options;
using ged_banque.Data;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace ged_banque.Controllers
{

    [Authorize(Roles = RoleNames.AdministrateurIT)]
    public class SupervisionController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IStockageFichiers _stockage;
        private readonly FileStorageOptions _options;
        private readonly ged_banque.Infrastructure.ShareUsageCache _usage;
        private readonly IStorageConsistencyService _consistency;
        private readonly ICurrentUser _currentUser;
        private readonly IMemoryCache _cache;

        private static string ReportKey(Guid id) => $"coherence-report:{id}";

        public SupervisionController(
            ApplicationDbContext context,
            IStockageFichiers stockage,
            IOptions<FileStorageOptions> options,
            ged_banque.Infrastructure.ShareUsageCache usage,
            IStorageConsistencyService consistency,
            ICurrentUser currentUser,
            IMemoryCache cache)
        {
            _cache = cache;
            _consistency = consistency;
            _currentUser = currentUser;
            _usage = usage;
            _context = context;
            _stockage = stockage;
            _options = options.Value;
        }

        // GET /Supervision
        public async Task<IActionResult> Index([FromServices] AntivirusHealth antivirus, [FromServices] IOptions<AuditOptions> audit)
        {
            var vm = new SupervisionViewModel();

            // Racine résolue par le service de stockage : garantit qu'on mesure exactement
            // le même dossier que celui utilisé pour enregistrer/lire les fichiers -
            // aucune duplication de la logique de résolution de chemin ici.
            string racine = _stockage.CheminRacine;
            vm.CheminRacineMesure = racine;

            // The share is measured once a night in the background (ShareUsageService); a page load never walks it.
            var mesure = _usage.Current;
            vm.DateMesureStockage = mesure?.MeasuredAt.ToLocalTime().DateTime;
            vm.NombreFichiers = mesure?.FileCount ?? 0;
            vm.EspaceUtiliseOctets = mesure?.UsedBytes ?? 0;


            long? capaciteConfiguree = _options.MaxCapacityBytes;
            if (capaciteConfiguree.HasValue && capaciteConfiguree.Value > 0)
            {
                vm.CapaciteTotaleOctets = capaciteConfiguree.Value;
            }
            else
            {
                vm.CapaciteTotaleOctets = MesurerCapaciteVolume(racine);
            }

            vm.EspaceLibreOctets = Math.Max(0, vm.CapaciteTotaleOctets - vm.EspaceUtiliseOctets);
            vm.PourcentageUtilisation = vm.CapaciteTotaleOctets > 0
                ? Math.Min(100.0, vm.EspaceUtiliseOctets * 100.0 / vm.CapaciteTotaleOctets)
                : 0;


            vm.SeuilAvertissementPourcent = _options.WarningThresholdPercent;
            vm.SeuilCritiquePourcent = _options.CriticalThresholdPercent;

            vm.NiveauAlerte = vm.PourcentageUtilisation >= vm.SeuilCritiquePourcent ? "Critique"
                : vm.PourcentageUtilisation >= vm.SeuilAvertissementPourcent ? "Avertissement"
                : "Normal";

            // The same two checks as /sante/pret ("antivirus", "audit"), shown to the administrator.
            vm.AntivirusInactif = antivirus.IsFailed;
            vm.JournalAuditReecrivable = audit.Value.RequireWriteOnly && await ged_banque.Infrastructure.AuditWriteOnlyCheck.CanRewriteAuditAsync(_context);

            // --- Compteurs généraux ---
            vm.NombreDocuments = await _context.Documents.CountAsync();
            vm.NombreVersions = await _context.Versions.CountAsync();
            // One card per document type of the database, whatever its name or code: a type an administrator creates later (or renames)
            // shows up here with its own count, with no change to the code.
            vm.DocumentsParType = await _context.TypesDocument.AsNoTracking()
                .OrderBy(t => t.LibellePluriel ?? t.Nom)
                .Select(t => new CompteurTypeDocument(
                    t.LibellePluriel ?? t.Nom, t.EstEspaceDedie ? t.Slug : null, t.Documents.Count()))
                .ToListAsync();


            // The sizes are the ones recorded when each version was written (VersionDocument.SizeBytes): the page never asks the file share
            // for the size or the presence of a file, version by version (a version without a recorded size counts for 0 until
            // --fill-file-hashes has filled it).
            var versions = await _context.Versions.AsNoTracking()
                .OrderBy(v => v.DateDebutValidite)
                .Select(v => new { v.DocumentId, v.DateDebutValidite, Direction = v.Document.Direction.Nom, v.SizeBytes })
                .ToListAsync();

            vm.RepartitionParDirection = versions
                .GroupBy(v => v.Direction)
                .Select(g => new StockageParDirection
                {
                    Direction = g.Key,
                    NombreDocuments = g.Select(v => v.DocumentId).Distinct().Count(),
                    TailleOctets = g.Sum(v => v.SizeBytes ?? 0)
                })
                .OrderByDescending(x => x.TailleOctets)
                .ToList();

            // --- Évolution du stockage dans le temps : taille cumulée jour après jour,
            // à partir des dates réelles de publication des versions. ---
            long cumul = 0;
            vm.EvolutionStockage = versions
                .Where(v => v.SizeBytes != null)
                .GroupBy(v => v.DateDebutValidite.Date)
                .OrderBy(g => g.Key)
                .Select(g => new PointEvolutionStockage
                {
                    Date = g.Key,
                    TailleCumuleeOctets = cumul += g.Sum(v => v.SizeBytes ?? 0)
                })
                .ToList();

            return View(vm);
        }


        // GET /Supervision/Coherence -> contrôle base <-> stockage (inventaire complet, affiché par pages).
        // À lancer avant une mise en production, après une restauration de la base, une reprise de données ou un changement
        // de serveur de fichiers. Lecture seule : les corrections passent par les actions POST ci-dessous.
        // A visit builds the inventory afresh (and keeps it under the identifier "r" for ten minutes); the pager links carry that
        // identifier, so turning the pages does not walk the whole share again at every click.
        public async Task<IActionResult> Coherence(int pp = 1, int pl = 1, int po = 1, int pa = 1, Guid? r = null)
        {
            if (r is not { } reportId || !_cache.TryGetValue(ReportKey(reportId), out ConsistencyReport? report) || report is null)
            {
                report = await _consistency.AnalyzeAsync();
                reportId = Guid.NewGuid();
                _cache.Set(ReportKey(reportId), report, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(10) });
            }

            return View(new CoherenceStockageViewModel
            {
                ReportId = reportId,
                CheminRacine = _stockage.CheminRacine,
                NombreVersions = report.VersionCount,
                NombreFichiersStockage = report.FileCount,
                Problemes = PagedList<VersionIssue>.Of(report.VersionIssues, pp),
                VersionsPerdues = PagedList<LostVersion>.Of(report.LostVersions, pl),
                Orphelins = PagedList<OrphanCandidate>.Of(report.Orphans, po),
                AutresFichiers = PagedList<string>.Of(report.OtherUnreferenced, pa)
            });
        }

        // « Réparer » : ne prend qu'un Id de version (jamais un chemin), ne supprime ni ne déplace aucun fichier.
        [HttpPost]
        public async Task<IActionResult> Reparer(Guid versionId)
        {
            bool repare = await _consistency.RepairAsync(versionId, await _currentUser.GetEmployeAsync());
            TempData[repare ? "Message" : "Erreur"] = repare
                ? "Chemin de la version corrigé."
                : "Rien à réparer pour cette version (le fichier n'a pas été retrouvé dans les dossiers du document).";
            return RedirectToAction(nameof(Coherence));
        }

        // « Rattacher » : le numéro de version est saisi explicitement, jamais deviné ; la version reste historique (non active).
        [HttpPost]
        public async Task<IActionResult> Rattacher(Guid documentId, string chemin, int numero)
        {
            var (ok, message) = await _consistency.AttachAsync(documentId, chemin, numero, await _currentUser.GetEmployeAsync());
            TempData[ok ? "Message" : "Erreur"] = message;
            return RedirectToAction(nameof(Coherence));
        }

        [HttpPost]
        public async Task<IActionResult> MettreEnQuarantaine(string chemin)
        {
            var (ok, message) = await _consistency.QuarantineAsync(chemin, await _currentUser.GetEmployeAsync());
            TempData[ok ? "Message" : "Erreur"] = message;
            return RedirectToAction(nameof(Coherence));
        }

        // Contrôle des empreintes de TOUT le stock, à la demande (le contrôle nocturne n'en examine qu'un trentième par nuit).
        [HttpPost]
        public async Task<IActionResult> VerifierEmpreintes()
        {
            int differences = await _consistency.VerifyHashesAsync(null);
            TempData[differences == 0 ? "Message" : "Erreur"] = differences == 0
                ? "Toutes les empreintes enregistrées correspondent aux fichiers."
                : $"{differences} fichier(s) ne correspondent plus à leur empreinte : une anomalie a été enregistrée pour chacun.";
            return RedirectToAction(nameof(Coherence));
        }

        private long MesurerCapaciteVolume(string racine)
        {
            try
            {
                Directory.CreateDirectory(racine); // au cas où le dossier n'existe pas encore
                string racineAbsolue = Path.GetFullPath(racine);
                string? lecteurRacine = Path.GetPathRoot(racineAbsolue);
                if (string.IsNullOrEmpty(lecteurRacine)) return 0;

                var lecteur = new DriveInfo(lecteurRacine);
                return lecteur.TotalSize;
            }
            catch
            {
                return 0;
            }
        }
    }
}
