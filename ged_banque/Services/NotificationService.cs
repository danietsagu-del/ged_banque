using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class NotificationService : INotificationService
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IFileCourriels _fileCourriels;
        private readonly ILogger<NotificationService> _logger;

        private readonly TimeProvider _time;
        private readonly IAccessSubjectLoader _subjects;
        private readonly IDocumentAccessPolicy _access;

        public NotificationService(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IFileCourriels fileCourriels,
            ILogger<NotificationService> logger, TimeProvider time,
            IAccessSubjectLoader subjects, IDocumentAccessPolicy access)
        {
            _time = time;
            _subjects = subjects;
            _access = access;
            _context = context;
            _userManager = userManager;
            _fileCourriels = fileCourriels;
            _logger = logger;
        }

        public async Task NotifierNouvelleDemandeAsync(Guid demandeId, CancellationToken ct = default)
        {
            var demande = await ChargerDemandeAsync(demandeId, ct);
            if (demande == null) return;

            string demandeur = $"{demande.Demandeur.Prenom} {demande.Demandeur.Nom}".Trim();
            string titre = "Nouvelle demande d'accès";

            // Une notification par administrateur : chacun a la sienne, personne ne lit
            // celle d'un autre.
            foreach (var (employe, adresse) in await ChargerAdministrateursAsync(ct))
            {
                string message =
                    $"Utilisateur : {demandeur}\n" +
                    $"Document : {await LibelleDocumentAsync(employe.UtilisateurId, demande.Document, ct)}\n" +
                    $"Motif : {demande.Motif}\n" +
                    $"Date : {demande.DateDemande:dd/MM/yyyy}";

                await CreerEtEnvoyerAsync(
                    employe.Id, adresse, TypeNotification.NouvelleDemandeAcces, titre, message, demande, ct);
            }
        }

        public async Task NotifierDecisionAsync(Guid demandeId, CancellationToken ct = default)
        {
            var demande = await ChargerDemandeAsync(demandeId, ct);
            if (demande == null) return;

            // The recipient may have lost sight of the document since: its reference is then withheld.
            string libelle = await LibelleDocumentAsync(demande.Demandeur.UtilisateurId, demande.Document, ct);
            // A disabled account receives neither a notification nor an e-mail.
            if (!await _context.Users.AsNoTracking().AnyAsync(u => u.Id == demande.Demandeur.UtilisateurId && u.EstActif, ct)) return;

            var (type, titre, message) = ConstruireMessageDecision(demande, libelle);
            if (type == null) return; // demande encore en attente : rien à notifier

            string? adresse = await AdresseDeAsync(demande.Demandeur, ct);

            await CreerEtEnvoyerAsync(
                demande.DemandeurId, adresse, type.Value, titre, message, demande, ct);
        }

        public async Task NotifierExpirationAsync(Guid demandeId, CancellationToken ct = default)
        {
            var demande = await ChargerDemandeAsync(demandeId, ct);
            if (demande == null) return;
            if (!await _context.Users.AsNoTracking().AnyAsync(u => u.Id == demande.Demandeur.UtilisateurId && u.EstActif, ct)) return;

            string libelle = await LibelleDocumentAsync(demande.Demandeur.UtilisateurId, demande.Document, ct);
            _context.Notifications.Add(new Notification
            {
                DestinataireId = demande.DemandeurId,
                Type = TypeNotification.AccessExpired,
                Titre = $"Accès expiré — {libelle}",
                Message = $"Votre accès au document {libelle} a pris fin (durée écoulée) et la copie a été supprimée.\n\n" +
                          "Soumettez une nouvelle demande si nécessaire.",
                DemandeAccesId = demande.Id,
                DocumentId = demande.DocumentId,
                EstLue = false
            });
            await _context.SaveChangesAsync(ct); // no e-mail is queued: an expiry is expected, not news
        }

        public async Task<NotificationsPage> ListerPagineAsync(
            AccessSubject subject, int page, int taillePage, CancellationToken ct = default)
        {
            taillePage = Math.Max(1, taillePage);
            if (subject.EmployeId is not { } destinataireId) return new NotificationsPage([], 1, 1, 0, 0);
            var mine = MineAndStillVisible(subject, destinataireId); // isolation par destinataire

            int total = await mine.CountAsync(ct);
            int unread = await mine.CountAsync(n => !n.EstLue, ct);
            int pageCount = Math.Max(1, (total + taillePage - 1) / taillePage);
            page = Math.Clamp(page, 1, pageCount);

            var items = await mine
                .Include(n => n.Document)
                .Include(n => n.DemandeAcces)
                .OrderByDescending(n => n.DateCreation).ThenBy(n => n.Id)
                .Skip((page - 1) * taillePage).Take(taillePage)
                .ToListAsync(ct);

            return new NotificationsPage(items, page, pageCount, total, unread);
        }

        // The notifications of ONE person. A publication is kept only while that person may still see its document: a document
        // blocked, archived (for an agent), deactivated or moved out of their reach leaves neither a line nor a number behind.
        private IQueryable<Notification> MineAndStillVisible(AccessSubject subject, Guid destinataireId)
        {
            var visible = _access.FilterVisible(subject, _context.Documents).Select(d => d.Id);
            return _context.Notifications.AsNoTracking()
                .Where(n => n.DestinataireId == destinataireId
                            && (n.Type != TypeNotification.DocumentPublished
                                || (n.DocumentId != null && visible.Contains(n.DocumentId.Value))));
        }

        public async Task<UnreadNotifications> CountUnreadAsync(AccessSubject subject, CancellationToken ct = default)
        {
            if (subject.EmployeId is not { } destinataireId) return UnreadNotifications.None;

            // One grouped query: the publications by document type, everything else under "no type".
            var groups = await MineAndStillVisible(subject, destinataireId)
                .Where(n => !n.EstLue)
                .GroupBy(n => n.Type == TypeNotification.DocumentPublished ? (Guid?)n.Document!.TypeDocumentId : null)
                .Select(g => new { TypeId = g.Key, Count = g.Count() })
                .ToListAsync(ct);

            return new UnreadNotifications(
                groups.Sum(g => g.Count),
                groups.Where(g => g.TypeId.HasValue).ToDictionary(g => g.TypeId!.Value, g => g.Count));
        }

        public async Task<int> NotifyPublicationAsync(
            Guid documentId, Guid? publisherEmployeId, int? newVersionNumber = null, CancellationToken ct = default)
        {
            var added = new List<Notification>();
            try
            {
                var document = await _context.Documents.AsNoTracking()
                    .Where(d => d.Id == documentId)
                    .Select(d => new { d.Reference, d.Titre, Type = d.TypeDocument.Nom })
                    .FirstOrDefaultAsync(ct);
                if (document is null) return 0;

                string titre = newVersionNumber is { } version
                    ? $"Nouvelle version publiée — {document.Reference} (v{version})"
                    : $"Nouveau document publié — {document.Reference}";
                string message =
                    $"Type : {document.Type}\n" +
                    $"Titre : {document.Titre}\n" +
                    $"Référence : {document.Reference}\n" +
                    $"Date : {_time.GetLocalNow().DateTime:dd/MM/yyyy}";

                // Everybody who may see the document (the same rule as the lists), except the person who published it.
                var recipients = (await _access.UsersWhoMaySeeAsync(documentId, null, ct))
                    .Where(r => r.EmployeId.HasValue && r.EmployeId != publisherEmployeId)
                    .Select(r => r.EmployeId!.Value)
                    .ToHashSet();
                if (recipients.Count == 0) return 0;

                // Whoever has not opened the document since its previous publication keeps one notification, with the new text.
                var pending = _context.Notifications
                    .Where(n => n.DocumentId == documentId && n.Type == TypeNotification.DocumentPublished && !n.EstLue);
                var alreadyTold = await pending.Select(n => n.DestinataireId).ToListAsync(ct);
                if (alreadyTold.Count > 0)
                {
                    var now = _time.GetLocalNow().DateTime;
                    await pending.ExecuteUpdateAsync(s => s
                        .SetProperty(n => n.Titre, titre)
                        .SetProperty(n => n.Message, message)
                        .SetProperty(n => n.DateCreation, now), ct);
                }

                foreach (var recipient in recipients.Except(alreadyTold))
                    added.Add(new Notification
                    {
                        DestinataireId = recipient, Type = TypeNotification.DocumentPublished,
                        Titre = titre, Message = message, DocumentId = documentId, EstLue = false
                    });

                _context.Notifications.AddRange(added);
                await _context.SaveChangesAsync(ct);
                return recipients.Count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The publication is already saved: its notifications must never undo it, nor stay in the tracker of the request.
                foreach (var notification in added) _context.Entry(notification).State = EntityState.Detached;
                _logger.LogError(ex, "The notifications of the publication of document {DocumentId} could not be created.", documentId);
                return 0;
            }
        }

        public async Task MarkDocumentReadAsync(Guid destinataireId, Guid documentId, CancellationToken ct = default)
        {
            var now = _time.GetLocalNow().DateTime;
            await _context.Notifications
                .Where(n => n.DestinataireId == destinataireId && !n.EstLue
                            && n.DocumentId == documentId && n.Type == TypeNotification.DocumentPublished)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.EstLue, true).SetProperty(n => n.DateLecture, now), ct);
        }

        public async Task MarkRequestHandledAsync(Guid demandeId, CancellationToken ct = default)
        {
            var now = _time.GetLocalNow().DateTime;
            await _context.Notifications
                .Where(n => n.DemandeAccesId == demandeId && n.Type == TypeNotification.NouvelleDemandeAcces && !n.EstLue)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.EstLue, true).SetProperty(n => n.DateLecture, now), ct);
        }

        public async Task MarkDecisionsReadAsync(Guid destinataireId, CancellationToken ct = default)
        {
            var now = _time.GetLocalNow().DateTime;
            await _context.Notifications
                .Where(n => n.DestinataireId == destinataireId && !n.EstLue && DecisionTypes.Contains(n.Type))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.EstLue, true).SetProperty(n => n.DateLecture, now), ct);
        }

        private static readonly TypeNotification[] DecisionTypes =
            [TypeNotification.DemandeAccesAcceptee, TypeNotification.DemandeAccesRefusee, TypeNotification.DemandeAccesRevoquee,
             TypeNotification.AccessExpired];

        // A decision read in the notification centre is read in "Mes demandes d'accès" too: the two badges tell the same story.
        private Task MarkRequestDecisionsSeenAsync(Guid destinataireId, IReadOnlyCollection<Guid> demandeIds, CancellationToken ct) =>
            demandeIds.Count == 0
                ? Task.CompletedTask
                : _context.DemandesAcces
                    .Where(d => demandeIds.Contains(d.Id) && d.DemandeurId == destinataireId
                                && d.Statut != StatutDemandeAcces.EnAttente && !d.NotificationLue)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.NotificationLue, true), ct);

        public async Task MarquerLueAsync(Guid notificationId, Guid destinataireId, CancellationToken ct = default)
        {
            // Le filtre sur le destinataire fait partie de la condition de recherche : une
            // notification appartenant à quelqu'un d'autre est simplement introuvable.
            var notification = await _context.Notifications
                .FirstOrDefaultAsync(n => n.Id == notificationId && n.DestinataireId == destinataireId, ct);

            if (notification == null || notification.EstLue) return;

            notification.EstLue = true;
            notification.DateLecture = _time.GetLocalNow().DateTime;
            await _context.SaveChangesAsync(ct);

            if (notification.DemandeAccesId is { } demandeId && DecisionTypes.Contains(notification.Type))
                await MarkRequestDecisionsSeenAsync(destinataireId, [demandeId], ct);
        }

        public async Task MarquerToutesLuesAsync(Guid destinataireId, CancellationToken ct = default)
        {
            var nonLues = await _context.Notifications
                .Where(n => n.DestinataireId == destinataireId && !n.EstLue)
                .ToListAsync(ct);

            if (nonLues.Count == 0) return;

            DateTime maintenant = _time.GetLocalNow().DateTime;
            foreach (var notification in nonLues)
            {
                notification.EstLue = true;
                notification.DateLecture = maintenant;
            }

            await _context.SaveChangesAsync(ct);

            var decided = nonLues
                .Where(n => n.DemandeAccesId.HasValue && DecisionTypes.Contains(n.Type))
                .Select(n => n.DemandeAccesId!.Value).Distinct().ToList();
            await MarkRequestDecisionsSeenAsync(destinataireId, decided, ct);
        }

        // Enregistre la notification interne puis DÉPOSE le courriel dans la file. L'envoi
        // réel est fait par ExpeditionCourrielsService : l'opération métier en cours n'attend
        // jamais le relais SMTP, et un relais lent ou en panne ne peut ni la ralentir ni la
        // faire échouer.
        private async Task CreerEtEnvoyerAsync(
            Guid destinataireId, string? adresse, TypeNotification type,
            string titre, string message, DemandeAccesDocument demande, CancellationToken ct)
        {
            var notification = new Notification
            {
                DestinataireId = destinataireId,
                Type = type,
                Titre = titre,
                Message = message,
                DemandeAccesId = demande.Id,
                DocumentId = demande.DocumentId,
                EstLue = false
            };

            // Notification and e-mail are saved TOGETHER (the queue call below saves the context once for both).
            _context.Notifications.Add(notification);

            if (string.IsNullOrWhiteSpace(adresse))
            {
                notification.ErreurEmail = "Aucune adresse de messagerie connue pour ce destinataire.";
                await _context.SaveChangesAsync(ct);
                _logger.LogWarning("Notification {Id} sans adresse de destination.", notification.Id);
                return;
            }

            await _fileCourriels.EnfilerAsync(adresse, $"[GED] {titre}", message, notification.Id, ct);
        }

        // The reference of the document as the recipient may see it: withheld when the recipient no longer
        // has access to the document (blocked, inactive, restricted to other directions). Evaluated with the
        // recipient's own access subject, never the sender's.
        private async Task<string> LibelleDocumentAsync(string recipientUserId, Document document, CancellationToken ct)
        {
            var subject = await _subjects.LoadAsync(recipientUserId, ct);
            bool visible = subject != null && await _access
                .FilterVisible(subject, _context.Documents.AsNoTracking().Where(d => d.Id == document.Id))
                .AnyAsync(ct);

            return visible ? document.Reference : "un document auquel vous n'avez plus accès";
        }

        private (TypeNotification? Type, string Titre, string Message) ConstruireMessageDecision(
            DemandeAccesDocument demande, string reference)
        {

            switch (demande.Statut)
            {
                case StatutDemandeAcces.Acceptee:
                    string echeance = demande.DateExpirationAcces.HasValue
                        ? $"Le document est disponible jusqu'au {demande.DateExpirationAcces.Value:dd/MM/yyyy} à {demande.DateExpirationAcces.Value:HH:mm}."
                        : "Le document est disponible depuis l'application, rubrique « Mes demandes ».";

                    return (TypeNotification.DemandeAccesAcceptee,
                        $"Demande d'accès acceptée — {reference}",
                        $"Votre demande d'accès au document {reference} a été acceptée.\n\n{echeance}");

                case StatutDemandeAcces.Refusee:
                    string motif = string.IsNullOrWhiteSpace(demande.MotifDecision)
                        ? "Non précisé."
                        : demande.MotifDecision!;

                    return (TypeNotification.DemandeAccesRefusee,
                        $"Demande d'accès refusée — {reference}",
                        $"Votre demande d'accès au document {reference} a été refusée.\n\nMotif : {motif}");

                case StatutDemandeAcces.Revoquee:
                    string motifRevocation = string.IsNullOrWhiteSpace(demande.MotifDecision)
                        ? "Non précisé."
                        : demande.MotifDecision!;

                    return (TypeNotification.DemandeAccesRevoquee,
                        $"Accès révoqué — {reference}",
                        $"Votre accès au document {reference} a été révoqué et la copie mise à disposition a été supprimée.\n\nMotif : {motifRevocation}");

                default:
                    return (null, string.Empty, string.Empty);
            }
        }

        private async Task<DemandeAccesDocument?> ChargerDemandeAsync(Guid demandeId, CancellationToken ct)
        {
            var demande = await _context.DemandesAcces
                .Include(da => da.Document)
                .Include(da => da.Demandeur)
                .FirstOrDefaultAsync(da => da.Id == demandeId, ct);

            if (demande == null)
                _logger.LogWarning("Notification impossible : demande {Id} introuvable.", demandeId);

            return demande;
        }

        // Employés rattachés à un compte AdministrateurIT actif, avec leur adresse.
        private async Task<List<(Employe Employe, string? Adresse)>> ChargerAdministrateursAsync(CancellationToken ct)
        {
            var utilisateurs = await _userManager.GetUsersInRoleAsync(RoleNames.AdministrateurIT);
            var identifiants = utilisateurs.Where(u => u.EstActif).Select(u => u.Id).ToList();

            var employes = await _context.Employes
                .Where(e => identifiants.Contains(e.UtilisateurId))
                .ToListAsync(ct);

            return employes
                .Select(e => (e, utilisateurs.FirstOrDefault(u => u.Id == e.UtilisateurId)?.Email))
                .ToList();
        }

        private async Task<string?> AdresseDeAsync(Employe employe, CancellationToken ct)
            => await _context.Users
                .Where(u => u.Id == employe.UtilisateurId)
                .Select(u => u.Email)
                .FirstOrDefaultAsync(ct);
    }
}
