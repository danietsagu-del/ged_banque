using ged_banque.Options;
using Microsoft.Extensions.Options;
using System.Data;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    // Service de fond qui vide la file des courriels : il prend les messages en attente,
    // les envoie, et réessaie plus tard ceux qui ont échoué. Les opérations métier
    // (acceptation d'une demande, soumission...) ne sont donc jamais ralenties ni mises en
    // échec par un relais SMTP lent ou injoignable.
    public class ExpeditionCourrielsService : BackgroundService
    {
        private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);
        /// <summary>Prefix of an error the relay will never accept (5xx): the message fails at once, no retry.</summary>
        public const string PermanentFailureMarker = "[permanent] ";
        private const int DelaiMaximalMinutes = 60;
        private const int DelaiInitialMinutes = 2;

        private readonly IServiceScopeFactory _fabriqueDePortees;
        private readonly ILogger<ExpeditionCourrielsService> _logger;
        private readonly TimeSpan _intervalle;
        private readonly int _maxTentatives;
        private readonly int _tailleLot;

        private readonly TimeProvider _time;
        private readonly bool _active;

        public ExpeditionCourrielsService(
            IServiceScopeFactory fabriqueDePortees,
            IOptions<EmailOptions> options,
            IOptions<BackgroundServicesOptions> background,
            ILogger<ExpeditionCourrielsService> logger, TimeProvider time)
        {
            _time = time;
            _active = background.Value.EmailDispatchEnabled;
            _fabriqueDePortees = fabriqueDePortees;
            _logger = logger;

            _intervalle = TimeSpan.FromSeconds(options.Value.DispatchIntervalSeconds);
            _maxTentatives = options.Value.MaxAttempts;
            _tailleLot = options.Value.DispatchBatchSize;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_active)
            {
                _logger.LogWarning("E-mail dispatch is disabled (BackgroundServices:EmailDispatchEnabled=false).");
                return;
            }

            _logger.LogInformation(
                "Expédition des courriels active (passage toutes les {Secondes} s, {Max} tentatives maximum).",
                _intervalle.TotalSeconds, _maxTentatives);

            using var minuterie = new PeriodicTimer(_intervalle, _time);
            do
            {
                await PasseExpeditionAsync(stoppingToken);
            }
            while (!stoppingToken.IsCancellationRequested && await minuterie.WaitForNextTickAsync(stoppingToken));
        }

        // A message that carries a password link is emptied once the link has expired (an unsent one is abandoned),
        // whether or not sending is active: the link must not linger in the database.
        private async Task PurgerCorpsExpiresAsync(ApplicationDbContext context, CancellationToken ct)
        {
            DateTime maintenant = _time.GetLocalNow().DateTime;

            await context.CourrielsSortants
                .Where(c => c.CorpsExpireLe != null && c.CorpsExpireLe <= maintenant && c.Statut == StatutCourriel.EnAttente)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Corps, string.Empty)
                    .SetProperty(c => c.Statut, StatutCourriel.Echec)
                    .SetProperty(c => c.DerniereErreur, "Lien expiré avant l'envoi : message abandonné."), ct);

            await context.CourrielsSortants
                .Where(c => c.CorpsExpireLe != null && c.CorpsExpireLe <= maintenant
                            && c.Statut != StatutCourriel.EnCours && c.Corps != string.Empty)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Corps, string.Empty), ct);
        }

        private async Task PasseExpeditionAsync(CancellationToken ct)
        {
            try
            {
                using var portee = _fabriqueDePortees.CreateScope();
                var fournisseur = portee.ServiceProvider;
                // Schema not ready (migrations not applied yet): the site answers 503 and so does the queue, quietly.
                if (!fournisseur.GetRequiredService<SchemaState>().IsReady) return;

                var context = fournisseur.GetRequiredService<ApplicationDbContext>();
                var email = fournisseur.GetRequiredService<IServiceEmail>();

                await PurgerCorpsExpiresAsync(context, ct);

                // Section Email inactive (development, acceptance): nothing is sent and nothing is marked as sent.
                if (!email.IsActive) return;

                // A full batch means more is probably waiting: the next batch follows at once, so a burst is drained in one
                // pass instead of one batch per interval. Each message is still saved right after it leaves.
                List<CourrielSortant> lot;
                do
                {
                    lot = await ReserverLotAsync(context, ct);

                    var stillAnnounceable = new Dictionary<Guid, bool>();
                    foreach (var courriel in lot)
                    {
                        if (ct.IsCancellationRequested) break;

                        // An announcement whose document was blocked, archived or deactivated while the message waited: it must not leave.
                        if (courriel.PublicationAnnouncementId is { } announcementId)
                        {
                            if (!stillAnnounceable.TryGetValue(announcementId, out var allowed))
                                stillAnnounceable[announcementId] = allowed = await context.PublicationAnnouncements.AnyAsync(a =>
                                    a.Id == announcementId && a.Document.EstActif && !a.Document.EstBloque
                                    && a.Document.Statut != StatutDocument.Archive, ct);
                            if (!allowed)
                            {
                                courriel.Statut = StatutCourriel.Echec;
                                courriel.Corps = string.Empty;
                                courriel.DerniereErreur = "Annulé : le document est bloqué, archivé ou inactif.";
                                await context.SaveChangesAsync(CancellationToken.None);
                                continue;
                            }
                        }

                        // The lease is renewed before each send (a slow relay must not let it expire under our feet).
                        courriel.ReservedAt = _time.GetLocalNow().DateTime;
                        await context.SaveChangesAsync(CancellationToken.None);

                        string? erreur = await email.EnvoyerAsync(
                            courriel.Destinataire, courriel.Sujet, courriel.Corps, ct);

                        if (erreur == null)
                            MarquerEnvoye(courriel);
                        else
                            MarquerEchec(courriel, erreur);

                        await MettreAJourNotificationAsync(context, courriel, ct);

                        // Saved after EACH message, and never cancelled halfway: a message that left must be recorded as
                        // sent even if the application is stopping, otherwise it would be sent again.
                        await context.SaveChangesAsync(CancellationToken.None);
                    }

                    context.ChangeTracker.Clear(); // a long drain must not keep every sent message in memory
                }
                while (lot.Count >= _tailleLot && !ct.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Arrêt de l'application.
            }
            catch (Exception ex)
            {
                // Base ou relais momentanément injoignable : le prochain passage réessaiera.
                _logger.LogError(ex, "Échec d'un passage d'expédition des courriels.");
            }
        }

        // Réserve un lot de messages : UPDLOCK + READPAST fait de la table une vraie file,
        // deux passages simultanés (ou deux instances de l'application) ne peuvent pas
        // prendre le même message, et donc pas l'envoyer deux fois.
        private async Task<List<CourrielSortant>> ReserverLotAsync(
            ApplicationDbContext context, CancellationToken ct)
        {
            DateTime maintenant = _time.GetLocalNow().DateTime;

            await using var transaction = await context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, ct);

            var lot = await context.CourrielsSortants
                .FromSql($@"
                    SELECT TOP ({_tailleLot}) *
                    FROM [CourrielsSortants] WITH (UPDLOCK, READPAST)
                    WHERE ([Statut] = {(int)StatutCourriel.EnAttente} AND [DateProchaineTentative] <= {maintenant})
                       OR ([Statut] = {(int)StatutCourriel.EnCours} AND [ReservedAt] < {maintenant - LeaseDuration})
                    ORDER BY [DateCreation]")
                .ToListAsync(ct);

            if (lot.Count == 0)
            {
                await transaction.CommitAsync(ct);
                return lot;
            }

            foreach (var courriel in lot)
            {
                courriel.Statut = StatutCourriel.EnCours;
                courriel.ReservedAt = maintenant;
            }

            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return lot;
        }

        private void MarquerEnvoye(CourrielSortant courriel)
        {
            courriel.Statut = StatutCourriel.Envoye;
            courriel.DateEnvoi = _time.GetLocalNow().DateTime;
            courriel.NombreTentatives++;
            courriel.DerniereErreur = null;
            courriel.Corps = string.Empty; // the body (it may hold a link) is not kept once the message has left
        }

        private void MarquerEchec(CourrielSortant courriel, string erreur)
        {
            bool permanent = erreur.StartsWith(PermanentFailureMarker, StringComparison.Ordinal);
            if (permanent) erreur = erreur[PermanentFailureMarker.Length..];

            courriel.NombreTentatives++;
            courriel.DerniereErreur = erreur;

            if (permanent || courriel.NombreTentatives >= _maxTentatives)
            {
                courriel.Statut = StatutCourriel.Echec;
                // Nothing worth keeping in a message that will never leave: the body (it may hold a link) goes. An announcement can
                // be put back in the queue from its own row (--requeue-failed-emails).
                courriel.Corps = string.Empty;
                _logger.LogWarning(
                    "Courriel abandonné après {Tentatives} tentatives ({Destinataire}) : {Erreur}",
                    courriel.NombreTentatives, ged_banque.Infrastructure.LogMasking.Email(courriel.Destinataire), erreur);
                return;
            }

            // The delay doubles at each failure (2, 4, 8, 16, 32 minutes) up to an hour between two attempts, so that a relay down for a
            // few hours does not make the messages fail for good (with the default 8 attempts the window is about 3 hours).
            double minutes = Math.Min(DelaiInitialMinutes * Math.Pow(2, courriel.NombreTentatives - 1), DelaiMaximalMinutes);
            courriel.Statut = StatutCourriel.EnAttente;
            courriel.DateProchaineTentative = _time.GetLocalNow().DateTime.AddMinutes(minutes);
        }

        // Report du résultat sur la notification interne, pour que l'utilisateur et
        // l'administrateur voient l'état réel de la remise.
        private static async Task MettreAJourNotificationAsync(
            ApplicationDbContext context, CourrielSortant courriel, CancellationToken ct)
        {
            if (courriel.NotificationId == null) return;

            var notification = await context.Notifications
                .FirstOrDefaultAsync(n => n.Id == courriel.NotificationId, ct);
            if (notification == null) return;

            if (courriel.Statut == StatutCourriel.Envoye)
            {
                notification.EmailEnvoye = true;
                notification.DateEnvoiEmail = courriel.DateEnvoi;
                notification.ErreurEmail = null;
            }
            else if (courriel.Statut == StatutCourriel.Echec)
            {
                notification.EmailEnvoye = false;
                notification.ErreurEmail = courriel.DerniereErreur;
            }
            // Statut EnAttente (nouvelle tentative programmée) : on ne signale rien encore.
        }
    }
}
