using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Security;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class ArchiveZipService : IArchiveZipService
    {
        // Segments de nomenclature des espaces historiques, par CODE DE RÉFÉRENCE (jamais par nom : renommer un
        // type ne doit pas changer les noms d'archives). Tout autre type retombe sur la normalisation de son
        // slug (voir ConstruireSegment).
        private static readonly Dictionary<string, string> SegmentsParCodeReference =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["PRO"] = "PROCEDURES",
                ["NSE"] = "NOTES_SERVICE"
            };

        private readonly ApplicationDbContext _context;
        private readonly IStockageFichiers _stockage;
        private readonly ILogger<ArchiveZipService> _logger;

        private readonly TimeProvider _time;

        public ArchiveZipService(
            ApplicationDbContext context,
            IStockageFichiers stockage,
            ILogger<ArchiveZipService> logger, TimeProvider time)
        {
            _time = time;
            _context = context;
            _stockage = stockage;
            _logger = logger;
        }

        public async Task<ResultatArchiveZip> CreerPourArchivageMasseAsync(
            IReadOnlyCollection<Document> documents,
            Guid? typeDocumentId,
            Guid? employeId,
            CancellationToken ct = default,
            string? baseName = null)
        {
            if (documents.Count == 0)
                throw new InvalidOperationException("Aucun document à placer dans l'archive.");

            // 1. Construction du ZIP sous un nom temporaire : aucun verrou de base n'est tenu
            // pendant la compression, qui peut durer sur un partage réseau.
            var (cheminTemporaire, entrees, tailleOctets, introuvables) =
                await ConstruireZipTemporaireAsync(documents, ct);

            if (entrees.Count == 0)
            {
                _stockage.Supprimer(cheminTemporaire);

                // Message explicite : le problème n'est pas la compression, ce sont les
                // fichiers qui manquent dans le stockage. On cite les références pour que
                // l'incohérence base / serveur de fichiers puisse être corrigée.
                throw new InvalidOperationException(
                    "aucun fichier physique n'a été trouvé dans le stockage pour ces documents ("
                    + string.Join(", ", introuvables.Take(10))
                    + (introuvables.Count > 10 ? ", ..." : "")
                    + "). Vérifiez la cohérence entre la base et le serveur de fichiers.");
            }

            // 2. Attribution du numéro et enregistrement, dans une seule transaction : le ZIP
            // n'est déplacé sous sa nomenclature définitive qu'une fois les lignes écrites,
            // et un échec du déplacement annule tout (jamais de ligne sans fichier).
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted, ct);

            // Emplacement courant du fichier : suivi pour pouvoir le nettoyer en cas d'échec,
            // qu'il soit encore temporaire ou déjà déplacé dans l'espace Archives.
            string cheminCourant = cheminTemporaire;

            try
            {
                var typeArchive = typeDocumentId == null ? null : await _context.TypesDocument
                    .AsNoTracking()
                    .Where(t => t.Id == typeDocumentId)
                    .Select(t => new { t.CodeReference, t.Slug })
                    .FirstOrDefaultAsync(ct);
                string segment = ConstruireSegment(typeArchive?.CodeReference, typeArchive?.Slug);
                int annee = _time.GetLocalNow().DateTime.Year;
                int numero = await ReserverNumeroAsync(annee, segment, ct);
                string nomFichier = string.IsNullOrWhiteSpace(baseName)
                    ? NomArchive(segment, annee, numero)
                    : await NomDisponibleAsync(baseName, ct);

                var archive = new ArchiveZip
                {
                    NomFichier = nomFichier,
                    Annee = annee,
                    Numero = numero,
                    SegmentType = segment,
                    TypeDocumentId = typeDocumentId,
                    DateArchivage = _time.GetLocalNow().DateTime,
                    NombreDocuments = entrees.Select(e => e.DocumentId).Distinct().Count(),
                    NombreFichiers = entrees.Count,
                    TailleOctets = tailleOctets,
                    Sha256 = await HacherAsync(cheminTemporaire, ct),
                    CreeParId = employeId,
                    CheminFichier = string.Empty // renseigné juste après le déplacement
                };

                foreach (var entree in entrees)
                    entree.ArchiveZipId = archive.Id;

                // Déplacement vers l'espace Archives du serveur de fichiers, sous la
                // nomenclature définitive. Le chemin reste logique, donc configurable.
                archive.CheminFichier = await _stockage.DeplacerAsync(
                    cheminTemporaire, EspaceStockage.Archives, null, ct, nomFichier);
                cheminCourant = archive.CheminFichier;

                // What reached the share must be what was built.
                if (!ContentIntegrity.Matches(archive.Sha256, await HacherAsync(archive.CheminFichier, ct)))
                    throw new ContentHashMismatchException($"L'archive « {nomFichier} » a été altérée pendant sa copie vers le serveur de fichiers.");

                _context.ArchivesZip.Add(archive);
                _context.EntreesArchiveZip.AddRange(entrees);
                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                _logger.LogInformation(
                    "Archive {Nom} créée : {Fichiers} fichier(s), {Documents} document(s), {Taille} octets, {Ignores} ignoré(s).",
                    archive.NomFichier, archive.NombreFichiers, archive.NombreDocuments,
                    archive.TailleOctets, introuvables.Count);

                return new ResultatArchiveZip(archive, introuvables);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);

                // The rows were never saved for good: they must not stay in the tracker, or the audit save that follows in
                // the caller would insert them.
                var added = _context.ChangeTracker.Entries()
                    .Where(e => e.State == EntityState.Added && e.Entity is ArchiveZip or EntreeArchiveZip).ToList();
                foreach (var entry in added.Where(e => e.Entity is EntreeArchiveZip)) entry.State = EntityState.Detached; // dependents first
                foreach (var entry in added.Where(e => e.Entity is ArchiveZip)) entry.State = EntityState.Detached;

                // Aucune ligne n'a été conservée : le fichier ne doit pas rester orphelin
                // dans l'espace Archives.
                _stockage.Supprimer(cheminCourant);
                throw;
            }
        }

        private async Task<string> HacherAsync(string cheminLogique, CancellationToken ct)
        {
            await using var flux = _stockage.OuvrirLecture(cheminLogique);
            return await ContentIntegrity.HashAsync(flux, ct);
        }

        public async Task<IReadOnlyList<EntreeArchiveZip>> RetrouverEntreesParDocumentAsync(
            Guid documentId, CancellationToken ct = default)
            => await _context.EntreesArchiveZip
                .AsNoTracking()
                .Include(e => e.ArchiveZip)
                .Where(e => e.DocumentId == documentId)
                .OrderByDescending(e => e.ArchiveZip.DateArchivage)
                .ThenBy(e => e.NomFichierDansZip)
                .ToListAsync(ct);

        // Compresse les fichiers dans un ZIP temporaire et prépare les lignes de traçabilité.
        // La liste des versions dont le fichier est introuvable est remontée à l'appelant.
        private async Task<(string CheminTemporaire, List<EntreeArchiveZip> Entrees, long Taille, List<string> Introuvables)>
            ConstruireZipTemporaireAsync(IReadOnlyCollection<Document> documents, CancellationToken ct)
        {
            var entrees = new List<EntreeArchiveZip>();
            var introuvables = new List<string>();
            var nomsUtilises = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var (flux, cheminTemporaire) = _stockage.CreerFichierTemporaire($"{Guid.NewGuid()}.zip");

            try
            {
                await using (flux)
                using (var zip = new ZipArchive(flux, ZipArchiveMode.Create))
                {
                    // Toutes les versions sont archivées, pas seulement l'active :
                    // l'historique reste complet à l'intérieur du ZIP.
                    foreach (var document in documents.OrderBy(d => d.Reference, StringComparer.Ordinal))
                    {
                        foreach (var version in document.Versions.OrderBy(v => v.NumeroVersion))
                        {
                            if (!_stockage.Existe(version.CheminFichier))
                            {
                                _logger.LogWarning(
                                    "Fichier introuvable pour la version v{Numero} du document {Reference} ({Chemin}) : exclu de l'archive.",
                                    version.NumeroVersion, document.Reference, version.CheminFichier);
                                introuvables.Add($"{document.Reference} v{version.NumeroVersion}");
                                continue;
                            }

                            string nomDansZip = ConstruireNomDansZip(document, version, nomsUtilises);
                            long taille = _stockage.ObtenirTaille(version.CheminFichier);

                            var entreeZip = zip.CreateEntry(nomDansZip, CompressionLevel.Optimal);
                            await using (var source = _stockage.OuvrirLecture(version.CheminFichier))
                            await using (var cible = entreeZip.Open())
                            {
                                await source.CopyToAsync(cible, ct);
                            }

                            entrees.Add(new EntreeArchiveZip
                            {
                                DocumentId = document.Id,
                                VersionDocumentId = version.Id,
                                NomFichierDansZip = nomDansZip,
                                ReferenceDocument = document.Reference, // recopiée, jamais régénérée
                                NumeroVersion = version.NumeroVersion,
                                TailleOctets = taille
                            });
                        }
                    }
                }
            }
            catch
            {
                _stockage.Supprimer(cheminTemporaire);
                throw;
            }

            long tailleZip = _stockage.ObtenirTaille(cheminTemporaire);
            return (cheminTemporaire, entrees, tailleZip, introuvables);
        }

        // Nom du fichier dans le ZIP : la référence du document (ex: PRO-0003.pdf) pour la
        // version active, suffixée du numéro de version pour les versions historiques.
        private static string ConstruireNomDansZip(
            Document document, VersionDocument version, HashSet<string> nomsUtilises)
        {
            // The reference is cleaned (an old one may contain separators) and the extension comes from the allowed list.
            string extension = AllowedFileTypes.SafeExtension(version.CheminFichier);
            string reference = SafePaths.SanitizeFileNamePart(document.Reference);
            string baseNom = version.EstActive
                ? reference
                : $"{reference}_v{version.NumeroVersion}";

            string nom = $"{baseNom}{extension}";

            // Filet de sécurité : deux fichiers ne peuvent jamais porter le même nom dans un
            // même ZIP (contrainte d'unicité également posée en base).
            int suffixe = 1;
            while (!nomsUtilises.Add(nom))
            {
                nom = $"{baseNom}_{suffixe}{extension}";
                suffixe++;
            }

            return nom;
        }

        // Numéro séquentiel par année, commun à tous les types (ARCHIVE_PROCEDURES_2026_0001
        // puis ARCHIVE_NOTES_SERVICE_2026_0002). Le verrou de plage empêche deux opérations
        // simultanées de réserver le même numéro ; l'index unique (Annee, Numero) reste le
        // garde-fou final.
        private static string NomArchive(string segment, int annee, int numero) => $"ARCHIVE_{segment}_{annee}_{numero:D4}.zip";

        // "<base>.zip", or "<base> (2).zip", "<base> (3).zip"... when the name is already used by a file or by a row (never overwritten).
        private async Task<string> NomDisponibleAsync(string baseName, CancellationToken ct)
        {
            for (int n = 1; ; n++)
            {
                string candidat = n == 1 ? $"{baseName}.zip" : $"{baseName} ({n}).zip";
                bool pris = _stockage.Existe($"{EspaceStockage.Archives}/{candidat}")
                            || await _context.ArchivesZip.AnyAsync(a => a.NomFichier == candidat, ct);
                if (!pris) return candidat;
            }
        }

        private async Task<int> ReserverNumeroAsync(int annee, string segment, CancellationToken ct)
        {
            await SqlAppLock.AcquireAsync(_context, $"archive-zip-number:{annee}", cancellationToken: ct);

            int dernier = await _context.ArchivesZip
                .Where(a => a.Annee == annee)
                .MaxAsync(a => (int?)a.Numero, ct) ?? 0;

            // After a restore of the database older than the share, a ZIP file can exist for a number the database no longer
            // knows: that number is skipped (the file is never overwritten, and never deleted).
            int numero = dernier + 1;
            while (_stockage.Existe($"{EspaceStockage.Archives}/{NomArchive(segment, annee, numero)}"))
                numero++;

            return numero;
        }

        // Segment de nomenclature : accents retirés, séparateurs remplacés par « _ »,
        // mise en majuscules (ex: « Note de service » -> NOTE_DE_SERVICE).
        internal static string ConstruireSegment(string? codeReference, string? slug)
        {
            if (!string.IsNullOrWhiteSpace(codeReference)
                && SegmentsParCodeReference.TryGetValue(codeReference.Trim(), out string? segmentConnu))
                return segmentConnu;

            if (string.IsNullOrWhiteSpace(slug)) return "DOCUMENTS";

            string sansAccents = new string(slug.Normalize(NormalizationForm.FormD)
                .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                .ToArray());

            var construction = new StringBuilder();
            foreach (char c in sansAccents.ToUpperInvariant())
            {
                if (char.IsLetterOrDigit(c) && c < 128) construction.Append(c);
                else if (construction.Length > 0 && construction[^1] != '_') construction.Append('_');
            }

            string segment = construction.ToString().Trim('_');
            return segment.Length == 0 ? "DOCUMENTS" : segment;
        }
    }
}
