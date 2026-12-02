using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
    // Traitement des demandes de consultation de documents archivés (AdministrateurIT uniquement).
    [Authorize(Roles = RoleNames.AdministrateurIT)]
    public class DemandesAccesController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IAuditService _audit;
        private readonly ICurrentUser _currentUser;
        private readonly IAccessRequestLifecycle _lifecycle;
        private readonly IAccessSubjectLoader _subjects;
        private readonly IDocumentAccessPolicy _access;
        private readonly ILogger<DemandesAccesController> _logger;

        private readonly TimeProvider _time;

        public DemandesAccesController(ApplicationDbContext context, UserManager<ApplicationUser> userManager,
            IAuditService audit, ILogger<DemandesAccesController> logger, TimeProvider time, ICurrentUser currentUser, IAccessRequestLifecycle lifecycle,
            IAccessSubjectLoader subjects, IDocumentAccessPolicy access)
        {
            _time = time;
            _context = context;
            _userManager = userManager;
            _audit = audit;
            _currentUser = currentUser;
            _lifecycle = lifecycle;
            _subjects = subjects;
            _access = access;
            _logger = logger;
        }

        // GET /DemandesAcces 
        public async Task<IActionResult> Index(StatutDemandeAcces? statut)
        {
            IQueryable<DemandeAccesDocument> requete = _context.DemandesAcces
                .Include(da => da.Document)
                .Include(da => da.Demandeur).ThenInclude(e => e.Direction)
                .Include(da => da.TraitePar)
                .Include(da => da.ArchiveZip);

            if (statut.HasValue)
                requete = requete.Where(da => da.Statut == statut.Value);

            var demandes = await requete
                .OrderByDescending(da => da.DateDemande)
                .ToListAsync();

            var vm = demandes.Select(da => new DemandeAccesListItemViewModel
            {
                Id = da.Id,
                Numero = da.Numero,
                NomArchiveZip = da.ArchiveZip?.NomFichier,
                NomFichierDansZip = da.NomFichierDansZip,
                DateExtraction = da.DateExtraction,
                DateMiseADisposition = da.DateMiseADisposition,
                DateExpirationAcces = da.DateExpirationAcces,
                DateSuppressionCopie = da.DateSuppressionCopie,
                DocumentId = da.DocumentId,
                DocumentReference = da.Document.Reference,
                DocumentTitre = da.Document.Titre,
                Demandeur = $"{da.Demandeur.Prenom} {da.Demandeur.Nom}",
                DemandeurDirection = da.Demandeur.Direction?.Nom ?? "",
                DateDemande = da.DateDemande,
                Motif = da.Motif,
                Statut = da.Statut,
                DateTraitement = da.DateTraitement,
                TraitePar = da.TraitePar == null ? null : $"{da.TraitePar.Prenom} {da.TraitePar.Nom}"
            }).ToList();

            // The screen disables "Accepter" (and says why) when acceptance is no longer possible.
            foreach (var item in vm.Where(i => i.Statut == StatutDemandeAcces.EnAttente))
                item.RaisonNonAcceptable = await WhyNotAcceptableAsync(demandes.First(d => d.Id == item.Id));

            ViewData["FiltreStatut"] = statut;
            ViewData["NombreEnAttente"] = await _context.DemandesAcces
                .CountAsync(da => da.Statut == StatutDemandeAcces.EnAttente);

            return View(vm);
        }

        // POST /DemandesAcces/Accepter
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Accepter(Guid id,
            [FromServices] IRecuperationArchiveService recuperation,
            [FromServices] INotificationService notifications)
            => await Traiter(id, StatutDemandeAcces.Acceptee, notifications, recuperation);

        // POST /DemandesAcces/Refuser
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Refuser(Guid id, string? motifDecision,
            [FromServices] INotificationService notifications)
            => await Traiter(id, StatutDemandeAcces.Refusee, notifications, motifDecision: motifDecision);

        // POST /DemandesAcces/Revoquer -> retire l'accès précédemment accordé au demandeur.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Revoquer(Guid id, string? motifDecision,
            [FromServices] IRecuperationArchiveService recuperation,
            [FromServices] INotificationService notifications)
        {
            var demande = await _context.DemandesAcces
                .Include(da => da.Document)
                .Include(da => da.Demandeur)
                .FirstOrDefaultAsync(da => da.Id == id);
            if (demande == null) return NotFound();

            // On ne peut révoquer qu'une demande précédemment acceptée.
            if (demande.Statut != StatutDemandeAcces.Acceptee)
            {
                TempData["Message"] = "Seule une demande acceptée peut être révoquée.";
                return RedirectToAction(nameof(Index));
            }

            var adminCourant = await _currentUser.GetEmployeAsync();

            // One gate for every transition: the copy is purged (idempotently) and the requester told if still active.
            await _lifecycle.RevokeAndPurgeAsync(demande.Id, motifDecision, adminCourant?.Id);

            string libelleDemandeur = $"{demande.Demandeur.Prenom} {demande.Demandeur.Nom}";
            await _audit.JournaliserAsync(adminCourant, TypeActionAudit.DemandeAccesRevoquee,
                demande.Document.Reference, $"Accès de « {libelleDemandeur} » révoqué.",
                documentId: demande.DocumentId);

            TempData["Message"] =
                $"Accès révoqué : « {demande.Document.Reference} » n'est plus consultable par le demandeur.";

            return RedirectToAction(nameof(Index));
        }

        // Why a pending request cannot be accepted now (null = it can): the document must still be archived, active and
        // not blocked, and the requester (judged with their own access subject) still active and able to see it.
        private async Task<string?> WhyNotAcceptableAsync(DemandeAccesDocument demande)
        {
            var document = await _context.Documents.AsNoTracking().FirstAsync(d => d.Id == demande.DocumentId);
            if (!document.EstActif) return "Le document n'est plus actif.";
            if (document.EstBloque) return "Le document est bloqué.";
            if (document.Statut != StatutDocument.Archive) return "Le document n'est plus archivé.";

            var userId = await _context.Employes.AsNoTracking().Where(e => e.Id == demande.DemandeurId).Select(e => e.UtilisateurId).FirstAsync();
            var subject = await _subjects.LoadAsync(userId);
            if (subject is null || !subject.IsActive) return "Le compte du demandeur est désactivé.";

            bool visible = await _access.FilterVisible(subject, _context.Documents.AsNoTracking().Where(d => d.Id == document.Id)).AnyAsync();
            return visible ? null : "Le demandeur n'a plus accès à ce document.";
        }

        // POST /DemandesAcces/RetryExtraction -> after a failed extraction: the dates start again, the requester is told again.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RetryExtraction(Guid id,
            [FromServices] IRecuperationArchiveService recuperation, [FromServices] INotificationService notifications)
        {
            var demande = await _context.DemandesAcces.Include(da => da.Document).Include(da => da.Demandeur).FirstOrDefaultAsync(da => da.Id == id);
            if (demande == null) return NotFound();
            if (demande.Statut != StatutDemandeAcces.Acceptee || !string.IsNullOrEmpty(demande.CheminFichierTemporaire))
            {
                TempData["Message"] = "Cette demande n'a pas besoin d'une nouvelle extraction.";
                return RedirectToAction(nameof(Index));
            }

            demande.DateMiseADisposition = _time.GetLocalNow().DateTime;
            demande.DateExpirationAcces = demande.DateMiseADisposition + recuperation.DureeAcces;
            demande.NotificationLue = false;
            await _context.SaveChangesAsync();

            try
            {
                await recuperation.ExtrairePourDemandeAsync(demande);
                await NotifierSansBloquerAsync(notifications, demande.Id);
                TempData["Message"] = "Extraction réussie : le demandeur a été prévenu.";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Retried extraction failed for access request {Number}.", demande.Numero);
                TempData["Erreur"] = "L'extraction a de nouveau échoué (détail dans le journal technique).";
            }

            return RedirectToAction(nameof(Index));
        }

        // La décision est déjà enregistrée : un incident de notification (relais SMTP
        // injoignable, par exemple) ne doit pas la faire échouer, seulement être tracé.
        private async Task NotifierSansBloquerAsync(INotificationService notifications, Guid demandeId)
        {
            try
            {
                await notifications.NotifierDecisionAsync(demandeId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Notification du demandeur impossible pour la demande {Id}.", demandeId);
                TempData["Avertissement"] =
                    "La décision est enregistrée, mais la notification du demandeur a échoué.";
            }
        }

        private async Task<IActionResult> Traiter(Guid id, StatutDemandeAcces decision,
            INotificationService notifications,
            IRecuperationArchiveService? recuperation = null,
            string? motifDecision = null)
        {
            var demande = await _context.DemandesAcces
                .Include(da => da.Document)
                .Include(da => da.Demandeur)
                .FirstOrDefaultAsync(da => da.Id == id);
            if (demande == null) return NotFound();

            var adminCourant = await _currentUser.GetEmployeAsync();

            if (demande.Statut != StatutDemandeAcces.EnAttente)
            {
                TempData["Message"] = "Cette demande a déjà été traitée.";
                return RedirectToAction(nameof(Index));
            }

            // Nobody decides their own request.
            if (adminCourant != null && demande.DemandeurId == adminCourant.Id)
            {
                TempData["Erreur"] = "Vous ne pouvez pas traiter votre propre demande.";
                return RedirectToAction(nameof(Index));
            }

            if (decision == StatutDemandeAcces.Acceptee && await WhyNotAcceptableAsync(demande) is { } reason)
            {
                TempData["Erreur"] = "Acceptation impossible : " + reason + " Vous pouvez refuser la demande.";
                return RedirectToAction(nameof(Index));
            }

            try
            {
                await _lifecycle.DecideAsync(demande.Id, decision, adminCourant?.Id, motifDecision);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another administrator decided first. Nothing of this call (notification, e-mail) is saved.
                _context.ChangeTracker.Clear();
                TempData["Message"] = "Demande déjà traitée.";
                return RedirectToAction(nameof(Index));
            }

            await _context.Entry(demande).ReloadAsync();

            // Récupération automatique du document : l'application retrouve elle-même le ZIP
            // à partir du DocumentId, en extrait le seul fichier concerné et le dépose dans
            // Temporaire/Demande_{Numero}/. L'administrateur n'ouvre jamais le serveur de
            // fichiers à la main.
            string? echecExtraction = null;
            if (decision == StatutDemandeAcces.Acceptee && recuperation != null)
            {
                try
                {
                    await recuperation.ExtrairePourDemandeAsync(demande);
                }
                catch (Exception ex)
                {
                    // L'acceptation reste valide : la copie sera retentée automatiquement à
                    // la première consultation du demandeur.
                    _logger.LogError(ex, "Extraction of the temporary copy failed for access request {Number}.", demande.Numero);
                    echecExtraction = "erreur lors de l'extraction (détail dans le journal technique).";
                }
            }

            // Le demandeur est prévenu dans l'application et par courriel. L'envoi a lieu
            // APRÈS l'extraction pour que le message porte la date d'expiration réelle.
            await NotifierSansBloquerAsync(notifications, demande.Id);

            var typeAction = decision == StatutDemandeAcces.Acceptee
                ? TypeActionAudit.DemandeAccesAcceptee
                : TypeActionAudit.DemandeAccesRefusee;
            string libelleDemandeur = $"{demande.Demandeur.Prenom} {demande.Demandeur.Nom}";

            string detailsAudit = $"Demande n° {demande.Numero} de « {libelleDemandeur} » traitée.";
            if (decision == StatutDemandeAcces.Acceptee)
            {
                detailsAudit += echecExtraction == null
                    ? $" Copie temporaire extraite de {demande.ArchiveZip?.NomFichier ?? "l'espace Archives"} : {demande.NomFichierDansZip ?? Path.GetFileName(demande.CheminFichierTemporaire ?? string.Empty)}."
                    : $" ÉCHEC d'extraction : {echecExtraction}";
            }

            await _audit.JournaliserAsync(adminCourant, typeAction, demande.Document.Reference,
                detailsAudit, echecExtraction == null ? ResultatAudit.Succes : ResultatAudit.Echec,
                documentId: demande.DocumentId);

            if (decision != StatutDemandeAcces.Acceptee)
            {
                TempData["Message"] = "Demande refusée. Le document reste inaccessible au demandeur.";
            }
            else if (echecExtraction == null)
            {
                TempData["Message"] =
                    $"Demande acceptée : « {demande.Document.Reference} » a été extrait des archives et est consultable par le demandeur.";
            }
            else
            {
                TempData["Erreur"] =
                    $"Demande acceptée, mais l'extraction depuis les archives a échoué ({echecExtraction}). Une nouvelle tentative aura lieu à la consultation.";
            }

            return RedirectToAction(nameof(Index));
        }
    }
}