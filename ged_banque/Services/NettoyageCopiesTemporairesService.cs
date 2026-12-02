using ged_banque.Data;
using ged_banque.Options;
using Microsoft.Extensions.Options;
namespace ged_banque.Services
{
    // Service de fond : révoque périodiquement les demandes dont la période de mise à disposition est
    // terminée (statut « révoquée », notification au demandeur) et supprime leurs copies temporaires.
    // Il ne touche QUE l'espace temporaire (garde-fou dans RecuperationArchiveService) :
    // les archives ZIP et les fichiers de l'espace Archives ne sont jamais concernés, et
    // les demandes restent en base pour la traçabilité.
    public class NettoyageCopiesTemporairesService : BackgroundService
    {
        private readonly IServiceScopeFactory _fabriqueDePortees;
        private readonly ILogger<NettoyageCopiesTemporairesService> _logger;
        private readonly TimeSpan _intervalle;
        private readonly TimeProvider _time;
        private readonly bool _active;

        public NettoyageCopiesTemporairesService(
            IServiceScopeFactory fabriqueDePortees,
            IOptions<ArchiveRetrievalOptions> options,
            IOptions<BackgroundServicesOptions> background,
            ILogger<NettoyageCopiesTemporairesService> logger,
            TimeProvider time)
        {
            _time = time;
            _active = background.Value.TemporaryCopyPurgeEnabled;
            _fabriqueDePortees = fabriqueDePortees;
            _logger = logger;

            _intervalle = TimeSpan.FromMinutes(options.Value.CleanupIntervalMinutes);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_active)
            {
                _logger.LogWarning("Temporary copy purge is disabled (BackgroundServices:TemporaryCopyPurgeEnabled=false).");
                return;
            }

            _logger.LogInformation(
                "Nettoyage des copies temporaires actif (passage toutes les {Minutes} minutes).",
                _intervalle.TotalMinutes);

            // Un premier passage au démarrage rattrape les copies expirées pendant un arrêt
            // de l'application.
            using var minuterie = new PeriodicTimer(_intervalle, _time);
            do
            {
                await PasseDeNettoyageAsync(stoppingToken);
            }
            while (!stoppingToken.IsCancellationRequested && await minuterie.WaitForNextTickAsync(stoppingToken));
        }

        private async Task PasseDeNettoyageAsync(CancellationToken ct)
        {
            try
            {
                // Le service de récupération est Scoped (il dépend du DbContext) : chaque
                // passage travaille dans sa propre portée.
                using var portee = _fabriqueDePortees.CreateScope();
                if (!portee.ServiceProvider.GetRequiredService<SchemaState>().IsReady) return; // schema not ready: nothing to purge yet
                var recuperation = portee.ServiceProvider.GetRequiredService<IRecuperationArchiveService>();

                // First the requests whose access period is over become "revoked" (copy purged, requester told); then any copy left
                // behind (a file that could not be deleted earlier, a request closed by another path) is swept.
                await portee.ServiceProvider.GetRequiredService<IAccessRequestLifecycle>().RevokeExpiredAsync(ct);
                await recuperation.PurgerCopiesExpireesAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Arrêt de l'application : rien à signaler.
            }
            catch (Exception ex)
            {
                // Une base ou un partage momentanément injoignable ne doit pas tuer le
                // service : le prochain passage réessaiera.
                _logger.LogError(ex, "Échec d'un passage de nettoyage des copies temporaires.");
            }
        }
    }
}
