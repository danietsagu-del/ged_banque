using ged_banque.Options;
using Microsoft.Extensions.Options;
using System.Data;
using System.IO.Compression;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Security;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class RecuperationArchiveService : IRecuperationArchiveService
    {
        // Durée de mise à disposition par défaut si rien n'est configuré : 24 h, soit
        // l'exemple « mise à disposition 10/08 10:00 -> expiration 11/08 10:00 ».

        private readonly ApplicationDbContext _context;
        private readonly IStockageFichiers _stockage;
        private readonly ILogger<RecuperationArchiveService> _logger;
        private readonly IVersionFileResolver _resolver;

        private readonly TimeProvider _time;
        private readonly ArchiveRetrievalOptions _options;

        public RecuperationArchiveService(
            ApplicationDbContext context,
            IStockageFichiers stockage,
            IOptions<ArchiveRetrievalOptions> options,
            ILogger<RecuperationArchiveService> logger, TimeProvider time, IVersionFileResolver resolver)
        {
            _resolver = resolver;
            _time = time;
            _context = context;
            _stockage = stockage;
            _logger = logger;

            _options = options.Value;
            DureeAcces = TimeSpan.FromHours(options.Value.AccessDurationHours);
        }

        public TimeSpan DureeAcces { get; }

        public async Task<CreationDemandeResultat> CreerDemandeAsync(
            Guid documentId, Guid demandeurId, string motif, CancellationToken ct = default)
        {
            // Même principe que la numérotation des références et des archives : verrou de
            // plage le temps de lire le dernier numéro, index unique en garde-fou final.
            // Le verrou est tenu jusqu'à l'insertion, sinon deux demandes concurrentes
            // pourraient réserver le même numéro ou contourner les plafonds.
            return await AmbientTransaction.RunAsync(_context, async () =>
            {
            await SqlAppLock.AcquireAsync(_context, "access-request-number", cancellationToken: ct);

            DateTime maintenant = _time.GetLocalNow().DateTime;

            // 1. Une seule demande en attente par document et par utilisateur.
            var enAttente = await _context.DemandesAcces.AsNoTracking().FirstOrDefaultAsync(da =>
                da.DocumentId == documentId && da.DemandeurId == demandeurId
                && da.Statut == Models.Enums.StatutDemandeAcces.EnAttente, ct);
            if (enAttente != null)
                return new CreationDemandeResultat(ResultatCreationDemande.DejaEnAttente, enAttente);

            // 2. Délai après un refus décidé par un administrateur (un « Doublon » de migration n'en est pas un).
            if (_options.RefusalCooldownHours > 0)
            {
                var dernierRefus = await _context.DemandesAcces.AsNoTracking()
                    .Where(da => da.DocumentId == documentId && da.DemandeurId == demandeurId
                        && da.Statut == Models.Enums.StatutDemandeAcces.Refusee && da.MotifDecision != "Doublon")
                    .OrderByDescending(da => da.DateTraitement ?? da.DateDemande)
                    .Select(da => (DateTime?)(da.DateTraitement ?? da.DateDemande))
                    .FirstOrDefaultAsync(ct);

                if (dernierRefus.HasValue)
                {
                    var possibleApres = dernierRefus.Value.AddHours(_options.RefusalCooldownHours);
                    if (possibleApres > maintenant)
                        return new CreationDemandeResultat(ResultatCreationDemande.DelaiApresRefus, null, possibleApres);
                }
            }

            // 3. Plafonds par utilisateur.
            int totalEnAttente = await _context.DemandesAcces.CountAsync(da =>
                da.DemandeurId == demandeurId && da.Statut == Models.Enums.StatutDemandeAcces.EnAttente, ct);
            if (totalEnAttente >= _options.MaxPendingRequestsPerUser)
                return new CreationDemandeResultat(ResultatCreationDemande.TropDeDemandesEnAttente);

            DateTime debutJournee = maintenant.Date;
            int aujourdhui = await _context.DemandesAcces.CountAsync(da =>
                da.DemandeurId == demandeurId && da.DateDemande >= debutJournee, ct);
            if (aujourdhui >= _options.MaxRequestsPerUserPerDay)
                return new CreationDemandeResultat(ResultatCreationDemande.LimiteJournaliereAtteinte);

            int dernier = await _context.DemandesAcces.MaxAsync(da => (int?)da.Numero, ct) ?? 0;

            var demande = new DemandeAccesDocument
            {
                Numero = dernier + 1,
                DocumentId = documentId,
                DemandeurId = demandeurId,
                DateDemande = maintenant,
                Motif = motif,
                Statut = Models.Enums.StatutDemandeAcces.EnAttente
            };

            _context.DemandesAcces.Add(demande);
            await _context.SaveChangesAsync(ct);
            return new CreationDemandeResultat(ResultatCreationDemande.Creee, demande);
            }, IsolationLevel.ReadCommitted, ct);
        }

        public async Task<string> ExtrairePourDemandeAsync(
            DemandeAccesDocument demande, CancellationToken ct = default)
        {
            var document = demande.Document
                ?? await _context.Documents.FirstAsync(d => d.Id == demande.DocumentId, ct);

            // La version à remettre est TOUJOURS la version active (jamais une ancienne copie restée dans un ZIP).
            var version = await _context.Versions
                .Where(v => v.DocumentId == demande.DocumentId)
                .OrderByDescending(v => v.EstActive)
                .ThenByDescending(v => v.NumeroVersion)
                .FirstOrDefaultAsync(ct)
                ?? throw new FileNotFoundException($"Le document « {document.Reference} » n'a aucune version enregistrée.");

            // 1. Le ZIP n'est utilisé que s'il contient exactement la version active ET a été fait après l'archivage actuel
            // du document (sinon c'est une trace d'un archivage antérieur) ; sinon, copie directe depuis archive/.
            var entree = await RetrouverEntreeArchiveAsync(document, version, ct);

            string cheminTemporaire;
            if (entree != null)
            {
                try
                {
                    cheminTemporaire = await ExtraireDepuisZipAsync(demande, entree, version, ct);
                }
                catch (Exception ex) when (ex is FileNotFoundException or InvalidDataException or DirectoryNotFoundException or ContentHashMismatchException)
                {
                    // Tout échec lié au ZIP (absent, illisible, entrée absente, empreinte différente) : repli sur archive/.
                    _logger.LogWarning(ex, "ZIP {Zip} unusable for access request {Numero}: falling back to the archive space.", entree.ArchiveZip?.NomFichier, demande.Numero);
                    SignalerAnomalie(demande, $"L'archive ZIP « {entree.ArchiveZip?.NomFichier} » est inutilisable pour « {document.Reference} » ({ex.GetType().Name}) : la copie a été prise dans l'espace Archives.");
                    entree = null;
                    cheminTemporaire = await CopierDepuisArchivesAsync(demande, document, version, ct);
                }
            }
            else
            {
                cheminTemporaire = await CopierDepuisArchivesAsync(demande, document, version, ct);
            }

            DateTime maintenant = _time.GetLocalNow().DateTime;

            demande.ArchiveZipId = entree?.ArchiveZipId;
            demande.NomFichierDansZip = entree?.NomFichierDansZip;
            demande.CheminFichierTemporaire = cheminTemporaire;
            demande.DateExtraction = maintenant;
            demande.DateSuppressionCopie = null;

            // La fenêtre d'accès est fixée à la PREMIÈRE mise à disposition : une
            // ré-extraction (dossier temporaire purgé) ne la prolonge jamais.
            if (!demande.DateMiseADisposition.HasValue)
            {
                demande.DateMiseADisposition = maintenant;
                demande.DateExpirationAcces = maintenant.Add(DureeAcces);
            }

            await _context.SaveChangesAsync(ct);

            _logger.LogInformation(
                "Demande {Numero} : copie temporaire créée ({Chemin}) depuis {Source}, accessible jusqu'au {Expiration}.",
                demande.Numero, cheminTemporaire,
                entree?.ArchiveZip?.NomFichier ?? "l'espace Archives",
                demande.DateExpirationAcces);

            return cheminTemporaire;
        }

        public async Task<string> ObtenirCopieTemporaireAsync(
            DemandeAccesDocument demande, CancellationToken ct = default)
        {
            // Garde-fou : une demande dont la fenêtre d'accès est passée ne doit jamais
            // provoquer de ré-extraction — sinon la purge serait sans effet.
            if (demande.DateExpirationAcces.HasValue && demande.DateExpirationAcces.Value <= _time.GetLocalNow().DateTime)
                throw new InvalidOperationException("La période de mise à disposition de ce document est terminée.");

            if (!string.IsNullOrWhiteSpace(demande.CheminFichierTemporaire)
                && _stockage.Existe(demande.CheminFichierTemporaire))
            {
                return demande.CheminFichierTemporaire;
            }

            // La copie a disparu (dossier temporaire purgé) : on la reconstitue à la volée
            // plutôt que de renvoyer une erreur au demandeur, dont l'accès reste valide.
            return await ExtrairePourDemandeAsync(demande, ct);
        }

        public async Task SupprimerCopieTemporaireAsync(
            DemandeAccesDocument demande, CancellationToken ct = default)
        {
            if (SupprimerFichierTemporaire(demande))
            {
                demande.DateSuppressionCopie = _time.GetLocalNow().DateTime;
                await _context.SaveChangesAsync(ct);
            }
        }

        public async Task<int> PurgerCopiesExpireesAsync(CancellationToken ct = default)
        {
            DateTime maintenant = _time.GetLocalNow().DateTime;

            // Expired copies, and copies of requests that are no longer "accepted" (revoked, closed): the file goes first,
            // then the path is cleared (a file that could not be deleted keeps its path for the next pass).
            var expirees = await _context.DemandesAcces
                .Where(da => da.CheminFichierTemporaire != null
                          && ((da.DateExpirationAcces != null && da.DateExpirationAcces <= maintenant)
                              || da.Statut != Models.Enums.StatutDemandeAcces.Acceptee))
                .ToListAsync(ct);

            if (expirees.Count == 0) return 0;

            int purgees = 0;
            foreach (var demande in expirees)
            {
                if (!SupprimerFichierTemporaire(demande)) continue;

                demande.DateSuppressionCopie = maintenant;
                purgees++;

                // Saved row by row: one failure never undoes the others.
                await _context.SaveChangesAsync(ct);
            }

            if (purgees > 0)
                _logger.LogInformation("{Purgees} copie(s) temporaire(s) expirée(s) supprimée(s).", purgees);

            return purgees;
        }

        // Supprime physiquement la copie et efface son chemin. Renvoie false si rien n'était
        // à supprimer. N'écrit pas en base : l'appelant décide quand sauvegarder.
        private bool SupprimerFichierTemporaire(DemandeAccesDocument demande)
        {
            string? chemin = demande.CheminFichierTemporaire;
            if (string.IsNullOrWhiteSpace(chemin)) return false;

            // Verrou de sécurité : la purge n'agit QUE dans l'espace temporaire. Une valeur
            // pointant ailleurs (archive, document) n'est jamais supprimée — le ZIP d'origine
            // et les fichiers archivés sont ainsi hors d'atteinte par construction.
            if (!_stockage.AppartientAEspace(chemin, EspaceStockage.Temporaire))
            {
                _logger.LogError(
                    "Purge refusée pour la demande {Numero} : « {Chemin} » n'est pas dans l'espace temporaire.",
                    demande.Numero, chemin);
                return false;
            }

            try
            {
                _stockage.Supprimer(chemin);
                _stockage.SupprimerDossierParentSiVide(chemin); // retire le dossier Demande_N vide
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Suppression de la copie temporaire de la demande {Numero} impossible.", demande.Numero);

                // The path is erased only after a successful deletion or when the file is gone: a locked file keeps its
                // path so that the next pass retries (the access itself is already closed).
                if (_stockage.Existe(chemin)) return false;
            }

            demande.CheminFichierTemporaire = null;
            demande.DateExtraction = null;
            return true;
        }

        // Entrée d'archive à extraire. Règle (plan 2.1) : le ZIP le plus récent qui contient la version ACTIVE du document,
        // et seulement s'il a été créé à la date d'archivage actuelle du document ou après (un ZIP plus ancien date d'un
        // archivage précédent : son contenu n'est pas celui du document tel qu'il est maintenant).
        private async Task<EntreeArchiveZip?> RetrouverEntreeArchiveAsync(Document document, VersionDocument version, CancellationToken ct)
        {
            var entrees = await _context.EntreesArchiveZip
                .Include(e => e.ArchiveZip)
                .Where(e => e.DocumentId == document.Id && e.NumeroVersion == version.NumeroVersion)
                .OrderByDescending(e => e.ArchiveZip.DateArchivage)
                .ToListAsync(ct);

            return entrees.FirstOrDefault(e => document.DateArchivage == null || e.ArchiveZip.DateArchivage >= document.DateArchivage);
        }

        // Extraction ciblée : on ouvre le ZIP en lecture et on ne sort QUE le fichier demandé. L'empreinte de ce qui est
        // extrait est comparée à celle enregistrée pour la version ; en cas de différence la copie est supprimée.
        private async Task<string> ExtraireDepuisZipAsync(
            DemandeAccesDocument demande, EntreeArchiveZip entree, VersionDocument version, CancellationToken ct)
        {
            var archive = entree.ArchiveZip
                ?? throw new FileNotFoundException("Archive ZIP introuvable pour ce document.");

            if (!_stockage.Existe(archive.CheminFichier))
                throw new FileNotFoundException($"L'archive « {archive.NomFichier} » est introuvable sur le serveur de fichiers.");

            await using var fluxZip = _stockage.OuvrirLecture(archive.CheminFichier);
            using var zip = new ZipArchive(fluxZip, ZipArchiveMode.Read); // InvalidDataException si le ZIP est illisible

            var entreeZip = zip.GetEntry(entree.NomFichierDansZip)
                ?? throw new FileNotFoundException(
                    $"Le fichier « {entree.NomFichierDansZip} » est absent de l'archive « {archive.NomFichier} ».");

            var (fluxCible, cheminLogique) = _stockage.CreerFichierTemporaire(
                SafePaths.SanitizeFileNamePart(Path.GetFileNameWithoutExtension(entree.NomFichierDansZip)) + AllowedFileTypes.SafeExtension(entree.NomFichierDansZip),
                DossierDemande(demande));

            try
            {
                string empreinte;
                await using (fluxCible)
                await using (var source = entreeZip.Open())
                {
                    empreinte = await ContentIntegrity.CopyAndHashAsync(source, fluxCible, ct);
                }

                if (!ContentIntegrity.Matches(version.Sha256, empreinte))
                    throw new ContentHashMismatchException($"L'empreinte de « {entree.NomFichierDansZip} » ne correspond pas à celle enregistrée.");
            }
            catch
            {
                _stockage.Supprimer(cheminLogique); // never leave a bad copy behind
                throw;
            }

            return cheminLogique;
        }

        // Repli : document archivé à l'unité (ou ZIP inutilisable). La copie temporaire est prise sur la version active dans
        // l'espace Archives (ou l'espace voisin, voir IVersionFileResolver), empreinte vérifiée — le demandeur passe
        // malgré tout par l'application, jamais par le partage réseau.
        private async Task<string> CopierDepuisArchivesAsync(
            DemandeAccesDocument demande, Document document, VersionDocument version, CancellationToken ct)
        {
            string chemin = await _resolver.ResolveAsync(version, document.Reference)
                ?? throw new FileNotFoundException($"Le fichier de « {document.Reference} » est introuvable sur le serveur de fichiers.");

            string nomFichier = $"{SafePaths.SanitizeFileNamePart(document.Reference)}{AllowedFileTypes.SafeExtension(chemin)}";
            var (fluxCible, cheminLogique) = _stockage.CreerFichierTemporaire(nomFichier, DossierDemande(demande));

            try
            {
                string empreinte;
                await using (fluxCible)
                await using (var source = _stockage.OuvrirLecture(chemin))
                {
                    empreinte = await ContentIntegrity.CopyAndHashAsync(source, fluxCible, ct);
                }

                if (!ContentIntegrity.Matches(version.Sha256, empreinte))
                    throw new ContentHashMismatchException($"L'empreinte du fichier de « {document.Reference} » ne correspond pas à celle enregistrée.");
            }
            catch
            {
                _stockage.Supprimer(cheminLogique);
                throw;
            }

            return cheminLogique;
        }

        // Anomalie ajoutée au contexte : elle est enregistrée avec la demande (même SaveChanges).
        private void SignalerAnomalie(DemandeAccesDocument demande, string description) =>
            _context.AnomaliesLog.Add(new AnomalieLog
            {
                Description = description, DateHeure = _time.GetLocalNow().DateTime,
                TypeAnomalie = Models.Enums.TypeAnomalie.IncoherenceStockage, DocumentId = demande.DocumentId, EstResolue = false
            });

        private static string DossierDemande(DemandeAccesDocument demande) => $"Demande_{demande.Numero}";
    }
}
