using ged_banque.Options;
using Microsoft.Extensions.Options;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ged_banque.Data;
using ged_banque.Infrastructure;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.ViewModels;
using ged_banque.Security;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services
{
    public class ImportDocumentsService : IImportDocumentsService
    {
        // Garde-fou : un parcours ne traite pas un partage entier d'un seul coup.
        private const int MaxFichiersParParcours = 500;

        private readonly ApplicationDbContext _context;
        private readonly IStockageFichiers _stockage;
        private readonly ILogger<ImportDocumentsService> _logger;

        private readonly string _racineConfiguree;
        private string? _dossierImpose;

        // The root every path of this request is resolved against: the configured import root, or, once narrowed with ConfineTo,
        // the folder of ONE space inside it. Folder browsing and the paths named by an uploaded CSV both go through it.
        public string CheminRacineFichiersHistoriques =>
            _dossierImpose is null ? _racineConfiguree : Path.Combine(_racineConfiguree, _dossierImpose);

        public void ConfineTo(string? folderName)
        {
            if (string.IsNullOrWhiteSpace(folderName)) { _dossierImpose = null; return; }

            var name = folderName.Trim();
            if (name is "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("The folder of a space must be a simple folder name.", nameof(folderName));
            _dossierImpose = name;
        }

        private readonly TimeProvider _time;
        private readonly ILoggerFactory _loggerFactory;
        private readonly IDocumentAccessPolicy _policy;
        private readonly IUploadGate _gate;
        private AccessSubject? _importer;

        // Who imports (ImportRules): decides the archived status and the author column. Never called = closed.
        public void ActAs(AccessSubject importer) => _importer = importer;

        public ImportDocumentsService(
            ApplicationDbContext context,
            IStockageFichiers stockage,
            IOptions<ImportOptions> options,
            IWebHostEnvironment environment,
            ILogger<ImportDocumentsService> logger, TimeProvider time, ILoggerFactory loggerFactory,
            IDocumentAccessPolicy policy, IUploadGate gate)
        {
            _policy = policy;
            _gate = gate;
            _loggerFactory = loggerFactory;
            _time = time;
            _context = context;
            _stockage = stockage;
            _logger = logger;

            // Dossier local de test par défaut (ImportTest/fichiers). En production, pointer
            // ImportationHistorique:CheminRacineFichiers vers le serveur de fichiers de la banque.
            string? configure = options.Value.FilesRootPath;
            _racineConfiguree = string.IsNullOrWhiteSpace(configure)
                ? Path.Combine(environment.ContentRootPath, "ImportTest", "fichiers")
                : configure.Trim();
        }

        public async Task<string> EnregistrerSourceAsync(IFormFile fichier, CancellationToken ct = default)
            => await _stockage.EnregistrerAsync(fichier, EspaceStockage.Temporaire, "import", ct);

        public Guid? IdentifiantImport(string cheminSourceTemporaire) =>
            Guid.TryParse(Path.GetFileNameWithoutExtension(cheminSourceTemporaire), out var id) ? id : null;

        // Only a file that THIS application wrote in temporaire/import/ can be found: the id is a Guid, never a path.
        public string? ResoudreSource(Guid identifiantImport) =>
            _stockage.ListerFichiers($"{EspaceStockage.Temporaire}/import")
                .Select(f => f.LogicalPath.Replace('\\', '/'))
                .FirstOrDefault(p => Guid.TryParse(Path.GetFileNameWithoutExtension(p), out var id) && id == identifiantImport);

        public async Task<ResultatAnalyseImportViewModel> AnalyserAsync(
            string cheminSourceTemporaire, Guid typeDocumentId, CancellationToken ct = default)
        {
            var type = await ChargerTypeAsync(typeDocumentId, ct)
                ?? throw new InvalidOperationException("Type de document introuvable.");

            var lignesBrutes = await LireLignesAsync(cheminSourceTemporaire, ct);
            return await AnalyserLignesAsync(lignesBrutes, type, ct);
        }

        public async Task<ResultatExecutionImportViewModel> ImporterLignesValidesAsync(
            string cheminSourceTemporaire,
            Guid typeDocumentId,
            Guid employeImportateurId,
            CancellationToken ct = default)
        {
            var type = await ChargerTypeAsync(typeDocumentId, ct)
                ?? throw new InvalidOperationException("Type de document introuvable.");

            var analyse = await AnalyserLignesAsync(await LireLignesAsync(cheminSourceTemporaire, ct), type, ct);
            return await ImporterLignesAsync(analyse, type, employeImportateurId, ct);
        }

        // Boucle d'importation commune au CSV et au parcours du serveur de fichiers : un
        // échec sur un document n'interrompt jamais les autres.
        private async Task<ResultatExecutionImportViewModel> ImporterLignesAsync(
            ResultatAnalyseImportViewModel analyse, TypeDocument type, Guid employeImportateurId, CancellationToken ct)
        {
            var resultat = new ResultatExecutionImportViewModel();
            var valides = analyse.Lignes.Where(l => l.StatutLigne == StatutLigneImport.Valide).ToList();

            foreach (var ligne in valides)
            {
                try
                {
                    await ImporterUneLigneAsync(ligne, type, employeImportateurId, ct);
                    resultat.NombreImportes++;
                }
                catch (AlreadyImportedException)
                {
                    resultat.NombreDejaImportes++;
                    resultat.Messages.Add($"{ligne.Reference} : déjà importé.");
                }
                catch (ImportFileRefusedException refus)
                {
                    resultat.NombreEchecs++;
                    resultat.Messages.Add($"{ligne.Reference} : {refus.Message}");
                }
                catch (Exception ex)
                {
                    resultat.NombreEchecs++;
                    _logger.LogError(ex, "Import of line {Reference} failed.", ligne.Reference);
                    resultat.Messages.Add($"{ligne.Reference} : échec à l'écriture (détail dans le journal technique).");
                    _logger.LogWarning(ex, "Échec d'importation de {Reference} ({Chemin}).",
                        ligne.Reference, ligne.CheminFichier);
                }
            }

            return resultat;
        }

        public async Task<ResultatAnalyseImportViewModel> AnalyserDossierAsync(
            string? sousDossier,
            Guid typeDocumentId,
            bool recursif = true,
            string? directionParDefaut = null,
            string? categorieParDefaut = null,
            CancellationToken ct = default)
        {
            var type = await ChargerTypeAsync(typeDocumentId, ct)
                ?? throw new InvalidOperationException("Type de document introuvable.");

            var (lignes, fichiersParcourus, message) = await ParcourirRepertoireAsync(
                sousDossier, type, recursif, directionParDefaut, categorieParDefaut, ct);

            var resultat = await AnalyserLignesAsync(lignes, type, ct);
            resultat.NombreFichiersParcourus = fichiersParcourus;
            resultat.MessageParcours = message;
            return resultat;
        }

        public async Task<ResultatExecutionImportViewModel> ImporterDossierAsync(
            string? sousDossier,
            Guid typeDocumentId,
            Guid employeImportateurId,
            bool recursif = true,
            string? directionParDefaut = null,
            string? categorieParDefaut = null,
            CancellationToken ct = default)
        {
            var type = await ChargerTypeAsync(typeDocumentId, ct)
                ?? throw new InvalidOperationException("Type de document introuvable.");

            // Le répertoire est re-parcouru au moment de l'importation : ce qui est importé
            // correspond à l'état réel du serveur de fichiers, pas à un aperçu périmé.
            var (lignes, _, _) = await ParcourirRepertoireAsync(
                sousDossier, type, recursif, directionParDefaut, categorieParDefaut, ct);

            var analyse = await AnalyserLignesAsync(lignes, type, ct);
            return await ImporterLignesAsync(analyse, type, employeImportateurId, ct);
        }

        // Parcourt physiquement le répertoire du serveur de fichiers et reconstitue, pour
        // chaque ancien fichier trouvé, les informations attendues par l'importation.
        private async Task<(List<LigneImportBrute> Lignes, int Fichiers, string Message)> ParcourirRepertoireAsync(
            string? sousDossier, TypeDocument type, bool recursif,
            string? directionParDefaut, string? categorieParDefaut, CancellationToken ct)
        {
            string racine = Path.GetFullPath(CheminRacineFichiersHistoriques);
            string dossier = racine;

            if (!string.IsNullOrWhiteSpace(sousDossier))
            {
                string relatif = sousDossier.Trim().Trim('"').Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                dossier = Path.GetFullPath(Path.Combine(racine, relatif));

                // Le sous-dossier ne peut jamais sortir de la racine configurée.
                if (!SafePaths.IsUnderRoot(racine, dossier) && !string.Equals(dossier.TrimEnd(Path.DirectorySeparatorChar), racine.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Le sous-dossier demandé est en dehors du répertoire configuré.");
            }

            // The folder of the space and every folder down to the browsed one: no junction leads out of the configured root.
            if (SafePaths.HasReparsePointBetween(_racineConfiguree, dossier))
                throw new InvalidOperationException("Le dossier demandé passe par un lien ou une jonction.");

            if (!Directory.Exists(dossier))
                throw new DirectoryNotFoundException($"Répertoire introuvable sur le serveur de fichiers : {dossier}");

            // A junction or symbolic link (a folder OR a file) is never followed: it could lead outside the import root, and the
            // enumeration must not descend into it (checking the file alone would not stop it).
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = recursif, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };
            var fichiers = Directory.EnumerateFiles(dossier, "*", options)
                .Where(f => AllowedFileTypes.IsAllowed(f) && !SafePaths.IsReparsePoint(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Files already imported are dropped BEFORE the per-pass limit: a re-run always moves on to new files
            // instead of being stuck on the first ones.
            var dejaImportees = (await _context.Documents.AsNoTracking().Where(d => d.EstImporte).Select(d => d.Reference).ToListAsync(ct))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            fichiers = fichiers
                .Where(f => !dejaImportees.Contains(ExtraireReference(Path.GetFileNameWithoutExtension(f), type)))
                .ToList();

            string message = $"{fichiers.Count} fichier(s) exploitable(s) trouvé(s) dans {dossier}.";
            var retenus = fichiers;

            if (fichiers.Count > MaxFichiersParParcours)
            {
                retenus = fichiers.Take(MaxFichiersParParcours).ToList();
                message += $" Seuls les {MaxFichiersParParcours} premiers sont traités : relancez le parcours après " +
                           "importation, ou ciblez un sous-dossier.";
            }

            var directions = await _context.Directions.ToListAsync(ct);
            var categories = await _context.Categories.Where(c => c.TypeDocumentId == type.Id).ToListAsync(ct);

            var lignes = new List<LigneImportBrute>();
            int numero = 0;

            foreach (var chemin in retenus)
            {
                ct.ThrowIfCancellationRequested();
                numero++;

                var info = new FileInfo(chemin);
                string cheminRelatif = Path.GetRelativePath(racine, chemin).Replace(Path.DirectorySeparatorChar, '/');
                var segments = cheminRelatif.Split('/', StringSplitOptions.RemoveEmptyEntries);
                string nomSansExtension = Path.GetFileNameWithoutExtension(chemin);

                lignes.Add(new LigneImportBrute
                {
                    NumeroLigne = numero,
                    // La référence historique est reprise du nom de fichier et conservée
                    // telle quelle : le générateur de références n'intervient jamais ici.
                    Reference = ExtraireReference(nomSansExtension, type),
                    Titre = ExtraireTitre(nomSansExtension),
                    Categorie = DeduireCategorie(segments, categories) ?? categorieParDefaut ?? string.Empty,
                    Direction = DeduireDirection(segments, directions) ?? directionParDefaut ?? string.Empty,
                    Date = (DeduireDate(nomSansExtension, segments) ?? DateFichier(info)).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
                    Statut = DeduireStatut(segments),
                    Auteur = string.Empty, // inconnu sur le serveur de fichiers : l'importateur fait foi
                    CheminFichier = cheminRelatif
                });
            }

            return (lignes, fichiers.Count, message);
        }

        // Référence historique : premier motif « lettres + chiffres » du nom de fichier
        // (PRO-0045, NSE_12, PROC 2018 07...). À défaut, le nom de fichier lui-même, qui
        // reste l'information d'origine.
        private static string ExtraireReference(string nomSansExtension, TypeDocument type)
        {
            var correspondance = Regex.Match(nomSansExtension, @"^\s*([A-Za-z]{2,10})[\s._-]*(\d{1,6})");
            if (correspondance.Success)
            {
                string prefixe = correspondance.Groups[1].Value.ToUpperInvariant();
                string numero = correspondance.Groups[2].Value;
                return $"{prefixe}-{numero}";
            }

            // Motif inversé (2018-PRO-12) ou nom libre : on garde le nom de fichier nettoyé.
            string secours = Regex.Replace(nomSansExtension.Trim(), @"\s+", " ");
            return secours.Length > 100 ? secours[..100] : secours;
        }

        // Nom du document : nom de fichier débarrassé de sa référence et de ses séparateurs.
        private static string ExtraireTitre(string nomSansExtension)
        {
            string reste = Regex.Replace(nomSansExtension, @"^\s*[A-Za-z]{2,10}[\s._-]*\d{1,6}[\s._-]*", "");
            // La date éventuellement présente dans le nom est déjà exploitée comme date de
            // publication : elle n'a pas à encombrer le titre.
            reste = Regex.Replace(reste, @"[\s._-]*(19|20)\d{2}[-_.]\d{1,2}[-_.]\d{1,2}", "");
            reste = Regex.Replace(reste, @"[_]+", " ");
            reste = Regex.Replace(reste, @"\s{2,}", " ").Trim(' ', '-', '.');

            if (string.IsNullOrWhiteSpace(reste))
                reste = Regex.Replace(nomSansExtension, @"[_]+", " ").Trim();

            return reste.Length > 200 ? reste[..200] : reste;
        }

        // Direction : segment de l'arborescence correspondant au code ou au nom d'une
        // direction existante (ex: Archives/JUR/2018/... -> direction JUR).
        private static string? DeduireDirection(string[] segments, List<Direction> directions)
        {
            foreach (var segment in segments)
            {
                string normalise = NormaliserEntete(segment);
                var trouvee = directions.FirstOrDefault(d =>
                    NormaliserEntete(d.Code) == normalise || NormaliserEntete(d.Nom) == normalise);
                if (trouvee != null)
                    return trouvee.Code;
            }

            return null;
        }

        private static string? DeduireCategorie(string[] segments, List<Categorie> categories)
        {
            foreach (var segment in segments)
            {
                string normalise = NormaliserEntete(segment);
                var trouvee = categories.FirstOrDefault(c => NormaliserEntete(c.Nom) == normalise);
                if (trouvee != null)
                    return trouvee.Nom;
            }

            return null;
        }

        // Statut : un dossier « archives » quelque part dans le chemin marque un document archivé.
        private static string DeduireStatut(string[] segments)
        {
            bool archive = segments.Take(Math.Max(segments.Length - 1, 0))
                .Any(seg => NormaliserEntete(seg).StartsWith("archiv"));
            return archive ? "Archive" : "En ligne";
        }

        // Date : millésime ou date complète repérée dans le nom du fichier ou l'arborescence.
        private static DateTime? DeduireDate(string nomSansExtension, string[] segments)
        {
            var dateComplete = Regex.Match(nomSansExtension, @"(20\d{2}|19\d{2})[-_.](\d{1,2})[-_.](\d{1,2})");
            if (dateComplete.Success
                && int.TryParse(dateComplete.Groups[1].Value, out int a)
                && int.TryParse(dateComplete.Groups[2].Value, out int m)
                && int.TryParse(dateComplete.Groups[3].Value, out int j)
                && m is >= 1 and <= 12 && a is >= 1900 and <= 2100 && j >= 1 && j <= DateTime.DaysInMonth(a, m))
            {
                return new DateTime(a, m, j);
            }

            foreach (var segment in segments.Reverse())
            {
                var annee = Regex.Match(segment, @"^(19|20)\d{2}$");
                if (annee.Success && int.TryParse(segment, out int millesime))
                    return new DateTime(millesime, 1, 1);
            }

            return null;
        }

        // À défaut d'indice dans les noms : la plus ancienne date connue du fichier.
        private static DateTime DateFichier(FileInfo info)
        {
            DateTime creation = info.CreationTime;
            DateTime modification = info.LastWriteTime;
            return creation < modification ? creation : modification;
        }

        private async Task ImporterUneLigneAsync(
            LigneImportViewModel ligne, TypeDocument type, Guid employeImportateurId, CancellationToken ct)
        {
            // Recontrôle d'unicité au moment de l'écriture (un autre import a pu passer entre-temps).
            if (!DocumentReferencePolicy.IsValidForNew(ligne.Reference.Trim()))
                throw new InvalidOperationException("La référence contient des caractères non autorisés (lettres, chiffres, point, tiret et soulignement ; 50 caractères maximum).");
            bool dejaPresente = await _context.Documents.AnyAsync(d => d.Reference == ligne.Reference, ct);
            if (dejaPresente)
                throw new InvalidOperationException($"La référence « {ligne.Reference} » existe déjà.");

            var categorie = await ResoudreCategorieAsync(type.Id, ligne.Categorie, ct)
                ?? throw new InvalidOperationException($"Catégorie « {ligne.Categorie} » introuvable.");
            var direction = await ResoudreDirectionAsync(ligne.Direction, ct)
                ?? throw new InvalidOperationException($"Direction « {ligne.Direction} » introuvable.");

            Guid auteurId = employeImportateurId;
            if (!string.IsNullOrWhiteSpace(ligne.Auteur) && ImportRules.AppliesAuthor(_importer))
            {
                var auteur = await ResoudreAuteurAsync(ligne.Auteur, ct);
                if (auteur != null)
                    auteurId = auteur.Value;
            }

            DateTime datePublication = ParserDate(ligne.Date) ?? _time.GetLocalNow().DateTime;
            StatutDocument statut = ParserStatut(ligne.Statut) ?? StatutDocument.EnCours;

            string? cheminPhysique = ResoudreFichierHistorique(ligne.CheminFichier);
            if (cheminPhysique == null)
                throw new FileNotFoundException($"Fichier introuvable : {ligne.CheminFichier}");

            var document = new Document
            {
                Reference = ligne.Reference.Trim(),
                Titre = ligne.Titre.Trim(),
                DatePublication = datePublication,
                EstActif = true,
                EstImporte = true,
                Statut = statut,
                ArchivedVia = statut == StatutDocument.Archive ? ArchivedVia.Import : ArchivedVia.None,
                DateArchivage = statut == StatutDocument.Archive ? datePublication : null,
                EmployeId = auteurId,
                DirectionId = direction.Id,
                CategorieId = categorie.Id,
                TypeDocumentId = type.Id,
                VisibleParTous = false
            };

            // Q2: "TOUS" opens the document to everybody; otherwise the listed directions, and the document's own direction
            // is ALWAYS included (an import never hides a document from the direction it belongs to).
            await ApplyVisibilityAsync(document, ligne.Visibilite, direction, ct);

            string espace = statut == StatutDocument.Archive ? EspaceStockage.Archives : EspaceStockage.Documents;
            // The file is copied BEFORE the row is saved; if anything fails afterwards the copy is removed again, and the
            // entities of this line leave the tracker (the next lines must not try to save them a second time).
            var tx = new FileTransaction(_stockage, _context, _time, _loggerFactory.CreateLogger<FileTransaction>());
            try
            {
                string empreinteSource;
                await using (var source = File.OpenRead(cheminPhysique))
                    empreinteSource = await ContentIntegrity.HashAsync(source, ct);

                string cheminLogique = await _stockage.CopierDepuisCheminPhysiqueAsync(
                    cheminPhysique, espace, document.Id.ToString(), ct);
                tx.OnRollback($"delete the imported copy {cheminLogique}", () =>
                {
                    _stockage.Supprimer(cheminLogique);
                    _stockage.SupprimerDossierParentSiVide(cheminLogique);
                    return Task.CompletedTask;
                });

                // What reached the share must be what was read.
                await using (var copie = _stockage.OuvrirLecture(cheminLogique))
                    if (!ContentIntegrity.Matches(empreinteSource, await ContentIntegrity.HashAsync(copie, ct)))
                        throw new ContentHashMismatchException($"La copie de « {ligne.Reference} » diffère du fichier source.");

                // The gate of every upload (content, Office container, antivirus) reads the COPY: what is checked is what is kept.
                if (await _gate.CheckAsync(() => _stockage.OuvrirLecture(cheminLogique), _stockage.ObtenirTaille(cheminLogique),
                        Path.GetFileName(cheminPhysique), null, ct) is { } fichierRefuse)
                    throw new ImportFileRefusedException(fichierRefuse);

                document.Versions.Add(new VersionDocument
                {
                    NumeroVersion = 1,
                    DateDebutValidite = datePublication,
                    DateFinValidite = null,
                    CheminFichier = cheminLogique,
                    EstActive = true,
                    Sha256 = empreinteSource,
                    SizeBytes = _stockage.ObtenirTaille(cheminLogique)
                });

                _context.Documents.Add(document);
                await _context.SaveChangesAsync(ct);
                tx.Commit();
            }
            catch (Exception ex)
            {
                // Dependents first (versions, join rows), then the document: detaching the parent first would sever a required relationship.
                var added = _context.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList();
                foreach (var entry in added.Where(e => e.Entity is not Document)) entry.State = EntityState.Detached;
                foreach (var entry in added.Where(e => e.Entity is Document)) entry.State = EntityState.Detached;
                await tx.RollbackAsync();

                // Another import (or a double click) saved the same reference between the check and the write.
                if (ex is DbUpdateException update && DatabaseErrors.IsUniqueViolation(update))
                    throw new AlreadyImportedException(ligne.Reference);
                throw;
            }
        }

        private async Task<ResultatAnalyseImportViewModel> AnalyserLignesAsync(
            List<LigneImportBrute> lignes, TypeDocument type, CancellationToken ct)
        {
            var referencesEnBase = new HashSet<string>(
                await _context.Documents.Select(d => d.Reference).ToListAsync(ct),
                StringComparer.OrdinalIgnoreCase);

            var referencesFichier = lignes
                .Select(l => l.Reference.Trim())
                .Where(r => r.Length > 0)
                .GroupBy(r => r, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var resultat = new ResultatAnalyseImportViewModel { NombreLignes = lignes.Count };

            foreach (var brute in lignes)
            {
                var vue = new LigneImportViewModel
                {
                    NumeroLigne = brute.NumeroLigne,
                    Reference = brute.Reference,
                    Titre = brute.Titre,
                    Categorie = brute.Categorie,
                    Direction = brute.Direction,
                    Date = brute.Date,
                    Statut = brute.Statut,
                    Auteur = brute.Auteur,
                    CheminFichier = brute.CheminFichier,
                    Visibilite = brute.Visibilite,
                    NomFichierOrigine = Path.GetFileName(brute.CheminFichier),
                    StatutLigne = StatutLigneImport.Valide
                };

                var erreurs = new List<string>();
                bool dejaPresent = false;

                if (string.IsNullOrWhiteSpace(brute.Reference))
                    erreurs.Add("Référence manquante (la référence historique doit être conservée telle quelle).");
                else if (referencesFichier.Contains(brute.Reference.Trim()))
                    erreurs.Add("Référence en double dans la source d'importation.");
                else if (referencesEnBase.Contains(brute.Reference.Trim()))
                    dejaPresent = true; // déjà dans la GED : ignoré, ce n'est pas une erreur

                if (string.IsNullOrWhiteSpace(brute.Titre))
                    erreurs.Add("Titre manquant.");

                if (string.IsNullOrWhiteSpace(brute.Categorie))
                    erreurs.Add("Catégorie manquante.");
                else if (await ResoudreCategorieAsync(type.Id, brute.Categorie, ct) == null)
                    erreurs.Add($"Catégorie inexistante pour le type « {type.Nom} » : {brute.Categorie}.");

                if (string.IsNullOrWhiteSpace(brute.Direction))
                    erreurs.Add("Direction manquante.");
                else if (await ResoudreDirectionAsync(brute.Direction, ct) == null)
                    erreurs.Add($"Direction inexistante : {brute.Direction}.");

                if (string.IsNullOrWhiteSpace(brute.Date))
                    erreurs.Add("Date manquante.");
                else if (ParserDate(brute.Date) == null)
                    erreurs.Add($"Date invalide : {brute.Date}.");

                var (visibiliteOk, visibiliteErreur) = await AnalyserVisibiliteAsync(brute.Visibilite, ct);
                if (!visibiliteOk) erreurs.Add(visibiliteErreur!);

                var statutLu = ParserStatut(brute.Statut);
                if (!string.IsNullOrWhiteSpace(brute.Statut) && statutLu == null)
                    erreurs.Add($"Statut inconnu : {brute.Statut}.");
                else if (statutLu == StatutDocument.Archive && !string.IsNullOrWhiteSpace(brute.Direction)
                         && await ResoudreDirectionAsync(brute.Direction, ct) is { } directionLue
                         && ImportRules.ArchiveRefusal(_policy, _importer, directionLue.Id) is { } archivageRefuse)
                    erreurs.Add(archivageRefuse);

                string? avertissement = null;
                if (!string.IsNullOrWhiteSpace(brute.Auteur))
                {
                    if (!ImportRules.AppliesAuthor(_importer)) avertissement = ImportRules.AuthorIgnored;
                    else if (await ResoudreAuteurAsync(brute.Auteur, ct) == null) erreurs.Add($"Auteur introuvable : {brute.Auteur}.");
                }

                if (string.IsNullOrWhiteSpace(brute.CheminFichier))
                    erreurs.Add("Chemin du fichier physique manquant.");
                else
                {
                    string extension = Path.GetExtension(brute.CheminFichier);
                    if (!AllowedFileTypes.IsAllowed(brute.CheminFichier))
                        erreurs.Add($"Type de fichier non autorisé : {extension}.");
                    else if (ResoudreFichierHistorique(brute.CheminFichier) is not { } physique)
                        erreurs.Add("Fichier physique introuvable.");
                    else if (await ImportContentCheck.RefusalAsync(physique, ct) is { } contenuRefuse)
                        erreurs.Add(contenuRefuse);
                }

                if (dejaPresent && erreurs.Count == 0)
                {
                    vue.StatutLigne = StatutLigneImport.DejaImporte;
                    vue.Message = "Déjà présent dans la GED : ignoré.";
                    resultat.NombreDejaImportes++;
                }
                else if (erreurs.Count > 0)
                {
                    vue.StatutLigne = StatutLigneImport.Erreur;
                    vue.Message = string.Join(" ", erreurs);
                    resultat.NombreErreurs++;
                }
                else
                {
                    vue.Message = "Prêt à importer (référence historique conservée)." + (avertissement is null ? "" : " " + avertissement);
                    resultat.NombreValides++;
                }

                resultat.Lignes.Add(vue);
            }

            return resultat;
        }

        private async Task<List<LigneImportBrute>> LireLignesAsync(string cheminSourceTemporaire, CancellationToken ct)
        {
            if (!_stockage.Existe(cheminSourceTemporaire))
                throw new FileNotFoundException("Le fichier d'analyse n'est plus disponible. Recommencez l'analyse.");

            byte[] octets = await _stockage.LireAsync(cheminSourceTemporaire, ct);
            string texte = DecodageTexte(octets);
            var lignesTexte = DecouperLignesCsv(texte);

            if (lignesTexte.Count == 0)
                return new List<LigneImportBrute>();

            char separateur = DetecterSeparateur(lignesTexte[0]);
            var entetes = ParserChampsCsv(lignesTexte[0], separateur)
                .Select(NormaliserEntete)
                .ToList();

            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < entetes.Count; i++)
            {
                string cle = AliasEntete(entetes[i]);
                if (!index.ContainsKey(cle))
                    index[cle] = i;
            }

            if (!index.ContainsKey("reference"))
                throw new InvalidOperationException("Colonne obligatoire manquante : Reference.");

            var lignes = new List<LigneImportBrute>();
            for (int i = 1; i < lignesTexte.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(lignesTexte[i]))
                    continue;

                var champs = ParserChampsCsv(lignesTexte[i], separateur);
                lignes.Add(new LigneImportBrute
                {
                    NumeroLigne = i + 1,
                    Reference = Champ(champs, index, "reference"),
                    Titre = Champ(champs, index, "titre"),
                    Categorie = Champ(champs, index, "categorie"),
                    Direction = Champ(champs, index, "direction"),
                    Date = Champ(champs, index, "date"),
                    Statut = Champ(champs, index, "statut"),
                    Auteur = Champ(champs, index, "auteur"),
                    CheminFichier = Champ(champs, index, "cheminfichier"),
                    Visibilite = Champ(champs, index, "visibilite")
                });
            }

            return lignes;
        }

        private string? ResoudreFichierHistorique(string cheminDeclare)
        {
            if (string.IsNullOrWhiteSpace(cheminDeclare))
                return null;

            string brut = cheminDeclare.Trim().Trim('"');

            // Absolute, UNC, device and stream paths are refused BEFORE any File.Exists: the file must live under the import root.
            if (Path.IsPathRooted(brut) || SafePaths.LooksDangerous(brut))
                return null;

            string racine = Path.GetFullPath(CheminRacineFichiersHistoriques);
            string combine = Path.GetFullPath(Path.Combine(racine, brut.Replace('/', Path.DirectorySeparatorChar)));

            if (!SafePaths.IsUnderRoot(racine, combine) || SafePaths.HasReparsePointBetween(_racineConfiguree, combine))
                return null;

            return File.Exists(combine) ? combine : null;
        }

        private async Task<TypeDocument?> ChargerTypeAsync(Guid typeDocumentId, CancellationToken ct)
            => await _context.TypesDocument.FirstOrDefaultAsync(t => t.Id == typeDocumentId, ct);

        // The look-ups are loaded ONCE per run into dictionaries (this service lives for one request, and so does an import): a
        // line no longer costs a query per category, direction and author, nor a scan of every employee.
        private readonly Dictionary<Guid, Dictionary<string, Categorie>> _categoriesByType = new();

        private async Task<Categorie?> ResoudreCategorieAsync(Guid typeId, string nom, CancellationToken ct)
        {
            if (!_categoriesByType.TryGetValue(typeId, out var byName))
            {
                byName = new Dictionary<string, Categorie>(StringComparer.OrdinalIgnoreCase);
                foreach (var categorie in await _context.Categories.Where(c => c.TypeDocumentId == typeId).ToListAsync(ct))
                    byName.TryAdd(categorie.Nom.Trim(), categorie);
                _categoriesByType[typeId] = byName;
            }

            return byName.GetValueOrDefault(nom.Trim());
        }

        private const string AllVisibility = "TOUS";

        // "TOUS", or direction CODES separated by "|". An unknown code makes the line invalid.
        private async Task<(bool Ok, string? Error)> AnalyserVisibiliteAsync(string? visibilite, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(visibilite) || string.Equals(visibilite.Trim(), AllVisibility, StringComparison.OrdinalIgnoreCase))
                return (true, null);

            await ChargerDirectionsAsync(ct);
            foreach (var code in visibilite.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!_directionsByCode!.ContainsKey(code))
                    return (false, $"Code de direction inconnu dans Visibilite : {code}.");
            }

            return (true, null);
        }

        private async Task ApplyVisibilityAsync(Document document, string? visibilite, Direction owner, CancellationToken ct)
        {
            if (string.Equals(visibilite?.Trim(), AllVisibility, StringComparison.OrdinalIgnoreCase))
            {
                document.VisibleParTous = true;
                return;
            }

            document.VisibleParTous = false;
            await ChargerDirectionsAsync(ct);
            foreach (var code in (visibilite ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (_directionsByCode!.TryGetValue(code, out var direction) && document.DirectionsAutorisees.All(d => d.Id != direction.Id))
                    document.DirectionsAutorisees.Add(direction);
            if (document.DirectionsAutorisees.All(d => d.Id != owner.Id)) document.DirectionsAutorisees.Add(owner);
        }

        private Dictionary<string, Direction>? _directionsByCode;
        private Dictionary<string, Direction>? _directionsByKey;

        private async Task ChargerDirectionsAsync(CancellationToken ct)
        {
            if (_directionsByCode is not null) return;

            _directionsByCode = new Dictionary<string, Direction>(StringComparer.OrdinalIgnoreCase);
            _directionsByKey = new Dictionary<string, Direction>(StringComparer.OrdinalIgnoreCase);
            foreach (var direction in await _context.Directions.ToListAsync(ct))
            {
                _directionsByCode.TryAdd(direction.Code.Trim(), direction);
                _directionsByKey.TryAdd(direction.Code.Trim(), direction);
                _directionsByKey.TryAdd(direction.Nom.Trim(), direction);
            }
        }

        private async Task<Direction?> ResoudreDirectionAsync(string valeur, CancellationToken ct)
        {
            await ChargerDirectionsAsync(ct);
            return _directionsByKey!.GetValueOrDefault(valeur.Trim());
        }

        private Dictionary<string, Guid>? _authorsByMatricule;
        private Dictionary<string, Guid>? _authorsByName;

        private async Task<Guid?> ResoudreAuteurAsync(string valeur, CancellationToken ct)
        {
            if (_authorsByMatricule is null)
            {
                _authorsByMatricule = new Dictionary<string, Guid>(StringComparer.Ordinal);
                _authorsByName = new Dictionary<string, Guid>(StringComparer.Ordinal);
                foreach (var e in await _context.Employes.AsNoTracking().Select(e => new { e.Id, e.Matricule, e.Prenom, e.Nom }).ToListAsync(ct))
                {
                    _authorsByMatricule.TryAdd(e.Matricule, e.Id);
                    _authorsByName.TryAdd(NormaliserNom($"{e.Prenom} {e.Nom}"), e.Id);
                    _authorsByName.TryAdd(NormaliserNom($"{e.Nom} {e.Prenom}"), e.Id);
                }
            }

            string cherche = valeur.Trim();
            if (_authorsByMatricule.TryGetValue(cherche, out var byMatricule)) return byMatricule;
            return _authorsByName!.TryGetValue(NormaliserNom(cherche), out var byName) ? byName : null;
        }

        internal static DateTime? ParserDate(string valeur)
        {
            string v = valeur.Trim();
            // dd/MM/yyyy and ISO only: no guessing (the old fallbacks read 03/04 as March or April depending on the machine).
            string[] formats = { "dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd/MM/yyyy HH:mm", "yyyy-MM-ddTHH:mm:ss" };
            return DateTime.TryParseExact(v, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        }

        internal static StatutDocument? ParserStatut(string valeur)
        {
            if (string.IsNullOrWhiteSpace(valeur))
                return StatutDocument.EnCours;

            string n = NormaliserEntete(valeur);
            if (n is "encours" or "enligne" or "actif" or "active" or "publie" or "publiee")
                return StatutDocument.EnCours;
            if (n is "archive" or "archivee" or "archives")
                return StatutDocument.Archive;
            return null;
        }

        private static string DecodageTexte(byte[] octets)
        {
            if (octets.Length >= 3 && octets[0] == 0xEF && octets[1] == 0xBB && octets[2] == 0xBF)
                return Encoding.UTF8.GetString(octets, 3, octets.Length - 3);
            // Valid UTF-8 without BOM, otherwise Windows-1252 (the encoding of an Excel export): accents stay readable.
            try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(octets); }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(1252).GetString(octets);
            }
        }

        // Splits the text into records: a line break INSIDE double quotes belongs to the field, not to the record.
        internal static List<string> DecouperLignesCsv(string texte)
        {
            var lignes = new List<string>();
            var courante = new StringBuilder();
            bool dansGuillemets = false;
            for (int i = 0; i < texte.Length; i++)
            {
                char c = texte[i];
                if (c == '"') dansGuillemets = !dansGuillemets;

                if (!dansGuillemets && (c == '\n' || c == '\r'))
                {
                    if (c == '\r' && i + 1 < texte.Length && texte[i + 1] == '\n') i++;
                    lignes.Add(courante.ToString());
                    courante.Clear();
                    continue;
                }

                courante.Append(c);
            }

            lignes.Add(courante.ToString());
            return lignes;
        }

        private static char DetecterSeparateur(string entete)
        {
            int pointsVirgule = entete.Count(c => c == ';');
            int virgules = entete.Count(c => c == ',');
            return pointsVirgule >= virgules ? ';' : ',';
        }

        private static List<string> ParserChampsCsv(string ligne, char separateur)
        {
            var champs = new List<string>();
            var courant = new StringBuilder();
            bool dansGuillemets = false;

            for (int i = 0; i < ligne.Length; i++)
            {
                char c = ligne[i];
                if (c == '"')
                {
                    if (dansGuillemets && i + 1 < ligne.Length && ligne[i + 1] == '"')
                    {
                        courant.Append('"');
                        i++;
                    }
                    else
                    {
                        dansGuillemets = !dansGuillemets;
                    }
                }
                else if (c == separateur && !dansGuillemets)
                {
                    champs.Add(courant.ToString().Trim());
                    courant.Clear();
                }
                else
                {
                    courant.Append(c);
                }
            }

            champs.Add(courant.ToString().Trim());
            return champs;
        }

        private static string Champ(List<string> champs, Dictionary<string, int> index, string cle)
        {
            if (!index.TryGetValue(cle, out int i) || i < 0 || i >= champs.Count)
                return string.Empty;
            return champs[i].Trim().Trim('"');
        }

        private static string AliasEntete(string normalise)
        {
            return normalise switch
            {
                "nom" or "nomdudocument" or "intitule" => "titre",
                "service" or "codedirection" or "directioncode" => "direction",
                "datepublication" or "datedepublication" => "date",
                "status" => "statut",
                "matricule" or "auteurhistorique" => "auteur",
                "visibilite" or "visibilitedudocument" or "diffusion" => "visibilite",
                "chemin" or "fichier" or "cheminacces" or "chemindacces" or "chemindufichier" => "cheminfichier",
                _ => normalise
            };
        }

        private static string NormaliserEntete(string valeur)
        {
            string forme = valeur.Trim().ToLowerInvariant()
                .Replace("é", "e").Replace("è", "e").Replace("ê", "e")
                .Replace("à", "a").Replace("â", "a")
                .Replace("î", "i").Replace("ï", "i")
                .Replace("ô", "o")
                .Replace("ù", "u").Replace("û", "u")
                .Replace("ç", "c");
            return Regex.Replace(forme, @"[^a-z0-9]", "");
        }

        private static string NormaliserNom(string valeur)
            => Regex.Replace(valeur.Trim().ToLowerInvariant(), @"\s+", " ");

        private sealed class LigneImportBrute
        {
            public int NumeroLigne { get; set; }
            public string Reference { get; set; } = string.Empty;
            public string Titre { get; set; } = string.Empty;
            public string Categorie { get; set; } = string.Empty;
            public string Direction { get; set; } = string.Empty;
            public string Date { get; set; } = string.Empty;
            public string Statut { get; set; } = string.Empty;
            public string Auteur { get; set; } = string.Empty;
            public string CheminFichier { get; set; } = string.Empty;
            public string Visibilite { get; set; } = string.Empty;
        }
    }
}

namespace ged_banque.Services
{
    /// <summary>The reference of an import line was saved by someone else in the meantime.</summary>
    public sealed class AlreadyImportedException(string reference) : Exception($"La référence « {reference} » est déjà importée.");
}
