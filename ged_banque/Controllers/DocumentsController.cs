using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Services;
using ged_banque.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;
using ged_banque.Security;

namespace ged_banque.Controllers
{
    [Authorize] // consultation ouverte aux 3 rôles connectés
    public class DocumentsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly IStockageFichiers _stockage;
        private readonly IGenerateurReferenceDocument _generateurReference;
        private readonly IAuditService _audit;

        private readonly TimeProvider _time;
        private readonly ICurrentUser _currentUser;
        private readonly IDocumentAccessPolicy _access;

        public DocumentsController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IStockageFichiers stockage,
            IGenerateurReferenceDocument generateurReference,
            IAuditService audit, TimeProvider time,
            ICurrentUser currentUser, IDocumentAccessPolicy access)
        {
            _currentUser = currentUser;
            _access = access;
            _time = time;
            _context = context;
            _userManager = userManager;
            _stockage = stockage;
            _generateurReference = generateurReference;
            _audit = audit;
        }

        private const string DownloadRefusedMessage =
            "Votre profil permet seulement de consulter les documents : le téléchargement n'est pas autorisé.";

        // The in-app notifications (bell and badges). Resolved on demand, like the logger, so that the shared constructor is untouched.
        private INotificationService Notifications => HttpContext.RequestServices.GetRequiredService<INotificationService>();

        // Technical log. Resolved on demand so that the constructor shared with the subclasses is untouched.
        private ILogger? _logger;
        private ILogger Logger => _logger ??=
            HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(GetType());

        // Null sur la page Documents générique ; surchargé par les espaces spécialisés.
        protected virtual string? TypeImposeNom => null; // label only (never used to filter or look up)
        protected virtual Guid? TypeImposeId => null;   // the dedicated space, resolved once per request
        protected virtual string? TypeImposeSlug => null; // its folder name in the import root (human resources import from there only)
        protected virtual string TitreListe => "Documents";
        protected virtual string LibelleBoutonCreation => "+ Nouveau document";
        protected virtual string TitreFormulaire => "Publier un document";
        protected virtual string MessageSuccesPublication => "Document publié avec succès.";
        protected virtual string LibelleAucunResultat => "Aucun document ne correspond à ces critères.";
        protected virtual string LibelleBoutonImportation => "Importer des documents";
        protected virtual string TitrePageImportation => "Importer des documents";
        protected virtual string LibelleConfirmerImportation => "Importer les lignes valides";

        private bool EstEspaceSpecialise => TypeImposeId != null;

        // What a user may read about a failure: a generic sentence and a reference an administrator can find in the log.
        private string IncidentReference() => $"(référence d'incident : {HttpContext.TraceIdentifier})";

        // What the export reads of a document (projected by the database: nothing else is loaded).
        private sealed record ExportRow(
            string Reference, string Titre, string Type, string Categorie, string Direction, DateTime DatePublication, StatutDocument Statut,
            DateTime? DateArchivage, bool VisibleParTous, List<string> DirectionCodes, string Auteur, int? ActiveVersion, bool EstBloque);

        private IActionResult VueDocuments(string nomVue, object? modele = null)
            => View($"~/Views/Documents/{nomVue}.cshtml", modele);

        // Documents shown per page of the list. (The export is not paged: it carries every document that matches.)
        private const int ListPageSize = 100;

        // Recherche partagée par l'affichage de la liste et par l'export : les deux
        // appliquent ainsi EXACTEMENT les mêmes filtres et le même contrôle de visibilité.
        // Un export ne doit jamais pouvoir contenir un document que la liste masquerait.
        // The query is only a filter: each caller projects what it needs (no entity is loaded or tracked, no Include).
        // The status says which documents the page shows: online for the lists, archived for the "Archives" page, null for every
        // status (only the figures above the list count both).
        private IQueryable<Document> RechercherDocuments(AccessSubject subject, RechercheDocumentViewModel filtres, StatutDocument? statut)
        {
            // The single access policy decides what the subject may see (the export uses it too).
            IQueryable<Document> requete = _access.FilterVisible(subject, _context.Documents).AsNoTracking();

            if (!string.IsNullOrWhiteSpace(filtres.MotCle))
            {
                string motCle = filtres.MotCle.Trim();
                requete = requete.Where(d =>
                    d.Reference.Contains(motCle) || d.Titre.Contains(motCle));
            }

            if (filtres.DirectionId.HasValue)
            {
                requete = requete.Where(d => d.DirectionId == filtres.DirectionId.Value);
            }

            if (filtres.CategorieId.HasValue)
            {
                requete = requete.Where(d => d.CategorieId == filtres.CategorieId.Value);
            }

            if (filtres.DateReference.HasValue)
            {
                DateTime date = filtres.DateReference.Value.Date;
                requete = requete.Where(d => d.Versions.Any(v =>
                    v.DateDebutValidite.Date <= date &&
                    (v.DateFinValidite == null || v.DateFinValidite.Value.Date >= date)));
            }

            if (statut is { } shown)
                requete = requete.Where(d => d.Statut == shown);

            if (filtres.DateArchivage.HasValue)
            {
                DateTime dateArchivage = filtres.DateArchivage.Value.Date;
                requete = requete.Where(d =>
                    d.DateArchivage != null && d.DateArchivage.Value.Date == dateArchivage);
            }

            // Plage de dates sur la date de publication : du jour « Du » au jour « Au » inclus ;
            // « Du » seul = ce jour-là uniquement.
            var (publieDepuis, publieAvant) = DateRangeFilter.Resolve(filtres.DateDebut, filtres.DateFin);
            if (publieDepuis.HasValue) requete = requete.Where(d => d.DatePublication >= publieDepuis.Value);
            if (publieAvant.HasValue) requete = requete.Where(d => d.DatePublication < publieAvant.Value);

            if (EstEspaceSpecialise)
            {
                var typeId = TypeImposeId!.Value;
                requete = requete.Where(d => d.TypeDocumentId == typeId);
            }

            return requete;
        }

        // The documents ONLINE (an archived document is not listed here: it is in the "Archives" page).
        public Task<IActionResult> Index(RechercheDocumentViewModel filtres, [FromServices] IDocumentListStats listStats)
            => ListAsync(filtres, listStats, archives: false);

        // GET /Documents/Archives (in a space: /espace/{slug}/Archives): the ARCHIVED documents the person may see, with the same search
        // and the same access rules as the list. Opening one still goes through the access policy (an agent files an access request).
        public Task<IActionResult> Archives(RechercheDocumentViewModel filtres, [FromServices] IDocumentListStats listStats)
            => ListAsync(filtres, listStats, archives: true);

        private async Task<IActionResult> ListAsync(RechercheDocumentViewModel filtres, IDocumentListStats listStats, bool archives)
        {
            filtres.Archives = archives; // the page decides, never the query string
            var shown = archives ? StatutDocument.Archive : StatutDocument.EnCours;
            var subject = await _currentUser.GetSubjectAsync();
            var requete = subject == null ? _context.Documents.Where(_ => false) : RechercherDocuments(subject, filtres, shown);

            // One page at a time, in the database: the count, then only the rows of the page, projected to what the list shows.
            filtres.TotalResultats = await requete.CountAsync();
            filtres.PageCount = Math.Max(1, (int)Math.Ceiling(filtres.TotalResultats / (double)ListPageSize));
            filtres.Page = Math.Clamp(filtres.Page, 1, filtres.PageCount);

            filtres.Resultats = await requete
                .OrderByDescending(d => d.DatePublication).ThenBy(d => d.Id)
                .Skip((filtres.Page - 1) * ListPageSize).Take(ListPageSize)
                .Select(d => new DocumentListItemViewModel
                {
                    Id = d.Id,
                    Reference = d.Reference,
                    Titre = d.Titre,
                    Direction = d.Direction.Nom,
                    Categorie = d.Categorie.Nom,
                    TypeDocument = d.TypeDocument.Nom,
                    DatePublication = d.DatePublication,
                    Auteur = d.Employe.Prenom + " " + d.Employe.Nom,
                    VisibleParTous = d.VisibleParTous,
                    EstBloque = d.EstBloque,
                    Statut = d.Statut,
                    DateArchivage = d.DateArchivage
                })
                .ToListAsync();

            filtres.Summary = subject == null ? DocumentListSummary.Empty : await listStats.ComputeAsync(
                RechercherDocuments(subject, new RechercheDocumentViewModel(), null), subject.EmployeId,
                filtres.Resultats.Select(r => r.Id).ToList(), _time.GetLocalNow().DateTime,
                withFigures: Request.Headers.XRequestedWith != "XMLHttpRequest"); // a refresh of the results only: no figures

            filtres.ManagedByHumanResources = EstEspaceSpecialise
                && await _context.TypesDocument.AnyAsync(t => t.Id == TypeImposeId && t.ManagedByHumanResources);
            filtres.DirectionsDisponibles = await _context.Directions.ToListAsync();
            filtres.CategoriesDisponibles = await _context.Categories.ToListAsync();
            AppliquerLibellesListe(filtres);
            if (archives)
            {
                filtres.TitrePage = EstEspaceSpecialise ? $"Archives : {TitreListe}" : "Archives";
                filtres.LibelleAucunResultat = "Aucun document archivé ne correspond à ces critères.";
            }

            return VueDocuments("Index", filtres);
        }

        // GET /Documents/ExporterExcel (dans un espace : /espace/{slug}/ExporterExcel)
        // Exporte la liste telle qu'elle est affichée, filtres compris, dans un fichier
        // que l'on ouvre et modifie directement dans Excel.
        // Format CSV point-virgule + BOM UTF-8 : Excel l'ouvre en colonnes sans assistant
        // d'importation, et le fichier reste lisible par n'importe quel tableur.
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT)]
        public async Task<IActionResult> ExporterExcel(RechercheDocumentViewModel filtres)
        {
            var subject = await _currentUser.GetSubjectAsync();
            var documents = subject == null
                ? new List<ExportRow>()
                : await RechercherDocuments(subject, filtres, filtres.Archives ? StatutDocument.Archive : StatutDocument.EnCours)
                    .AsSplitQuery() // the allowed directions are a collection: a second query instead of a product of rows
                    .OrderByDescending(d => d.DatePublication).ThenBy(d => d.Id)
                    .Select(d => new ExportRow(
                        d.Reference, d.Titre, d.TypeDocument.Nom, d.Categorie.Nom, d.Direction.Nom, d.DatePublication, d.Statut,
                        d.DateArchivage, d.VisibleParTous, d.DirectionsAutorisees.Select(dir => dir.Code).ToList(),
                        d.Employe.Prenom + " " + d.Employe.Nom,
                        d.Versions.Where(v => v.EstActive).Select(v => (int?)v.NumeroVersion).FirstOrDefault(), d.EstBloque))
                    .ToListAsync();

            var contenu = new StringBuilder();
            contenu.AppendLine(string.Join(";", new[]
            {
                "Reference", "Titre", "Type", "Categorie", "Direction", "Date de publication",
                "Statut", "Date d'archivage", "Visibilite", "Auteur", "Version active", "Bloque"
            }));

            foreach (var d in documents)
            {
                string visibilite = d.VisibleParTous
                    ? "Tous"
                    : string.Join(" / ", d.DirectionCodes);

                contenu.AppendLine(string.Join(";", new[]
                {
                    ChampCsv(d.Reference),
                    ChampCsv(d.Titre),
                    ChampCsv(d.Type),
                    ChampCsv(d.Categorie),
                    ChampCsv(d.Direction),
                    ChampCsv(d.DatePublication.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
                    ChampCsv(d.Statut == StatutDocument.Archive ? "Archive" : "En ligne"),
                    ChampCsv(d.DateArchivage?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? ""),
                    ChampCsv(visibilite),
                    ChampCsv(d.Auteur),
                    ChampCsv(d.ActiveVersion is { } version ? $"v{version}" : ""),
                    ChampCsv(d.EstBloque ? "Oui" : "Non")
                }));
            }

            // BOM UTF-8 : sans lui, Excel affiche les accents en caractères illisibles.
            byte[] octets = Encoding.UTF8.GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(contenu.ToString()))
                .ToArray();

            string nomFichier = $"{NomExport()}_{_time.GetLocalNow().DateTime:yyyyMMdd_HHmm}.csv";

            var employeCourant = await RecupererEmployeCourantAsync();
            await _audit.JournaliserAsync(employeCourant, TypeActionAudit.ExportationListe,
                TitreListe, $"Export de {documents.Count} document(s) vers un tableur.");

            return File(octets, "text/csv; charset=utf-8", nomFichier);
        }

        // Nom de fichier dérivé du titre de la liste : fonctionne pour les espaces
        // historiques comme pour tout type créé plus tard, sans cas particulier.
        private string NomExport() => NomDeFichier(EstEspaceSpecialise ? TitreListe : "documents");

        private static string NomDeFichier(string libelle)
        {
            string sansAccents = new string(libelle.Normalize(NormalizationForm.FormD)
                .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c)
                            != System.Globalization.UnicodeCategory.NonSpacingMark)
                .ToArray());

            var construction = new StringBuilder();
            foreach (char c in sansAccents.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) && c < 128) construction.Append(c);
                else if (construction.Length > 0 && construction[^1] != '_') construction.Append('_');
            }

            string nom = construction.ToString().Trim('_');
            return nom.Length == 0 ? "documents" : nom;
        }

        // Échappement CSV : guillemets doublés, champ encadré s'il contient un séparateur,
        // un guillemet ou un saut de ligne. Un champ commençant par =, +, - ou @ est
        // préfixé d'une apostrophe : sans cela, Excel l'interpréterait comme une formule
        // (un titre de document ne doit jamais devenir du code exécutable).
        internal static string ChampCsv(string? valeur)
        {
            string texte = (valeur ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();

            if (texte.Length > 0 && (texte[0] == '=' || texte[0] == '+' || texte[0] == '-' || texte[0] == '@'))
                texte = "'" + texte;

            if (texte.Contains(';') || texte.Contains('"'))
                texte = "\"" + texte.Replace("\"", "\"\"") + "\"";

            return texte;
        }

        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> Importer([FromServices] IImportDocumentsService import)
        {
            if (!EstEspaceSpecialise)
                return NotFound();
            if (await ImportForbiddenAsync(import) is { } importRefus) return importRefus;

            ConfigurerRetourImport();
            return VueDocuments("Importer", await ConstruireVmImportAsync(import));
        }

        // Fabrique le modèle de la page d'importation, avec les listes servant de valeurs
        // de repli lorsque l'arborescence du serveur de fichiers ne dit ni la direction ni
        // la catégorie d'un ancien document.
        private async Task<ImportDocumentsViewModel> ConstruireVmImportAsync(IImportDocumentsService import)
        {
            var typeDocument = await _context.TypesDocument
                .FirstOrDefaultAsync(t => t.Id == TypeImposeId);

            return new ImportDocumentsViewModel
            {
                TypeNom = TypeImposeNom!,
                TitrePage = TitrePageImportation,
                LibelleConfirmer = LibelleConfirmerImportation,
                CheminRacineFichiersHistoriques = import.CheminRacineFichiersHistoriques,
                DirectionsDisponibles = await _context.Directions.OrderBy(d => d.Nom).ToListAsync(),
                CategoriesDisponibles = typeDocument == null
                    ? new List<Categorie>()
                    : await _context.Categories
                        .Where(c => c.TypeDocumentId == typeDocument.Id)
                        .OrderBy(c => c.Nom)
                        .ToListAsync()
            };
        }

        // POST /espace/{slug}/AnalyserImportDossier -> parcourt le serveur de fichiers et
        // présente ce qui a été retrouvé, sans rien écrire en base.
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> AnalyserImportDossier(
            string? sousDossier, bool recursif, string? directionParDefaut, string? categorieParDefaut,
            [FromServices] IImportDocumentsService import)
        {
            if (!EstEspaceSpecialise)
                return NotFound();
            if (await ImportForbiddenAsync(import) is { } importRefus) return importRefus;

            ConfigurerRetourImport();
            var vm = await ConstruireVmImportAsync(import);
            vm.ModeDossier = true;
            vm.SousDossier = sousDossier;
            vm.Recursif = recursif;
            vm.DirectionParDefaut = directionParDefaut;
            vm.CategorieParDefaut = categorieParDefaut;

            try
            {
                vm.Analyse = await import.AnalyserDossierAsync(
                    sousDossier, TypeImposeId!.Value, recursif, directionParDefaut, categorieParDefaut);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Browsing the import folder failed.");
                ModelState.AddModelError(string.Empty, "Parcours impossible. Vérifiez le dossier demandé. " + IncidentReference());
            }

            return VueDocuments("Importer", vm);
        }

        // POST /espace/{slug}/ConfirmerImportDossier -> importe tout ce que le parcours a
        // jugé valide. Les documents déjà présents sont ignorés : l'opération est rejouable.
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> ConfirmerImportDossier(
            string? sousDossier, bool recursif, string? directionParDefaut, string? categorieParDefaut,
            [FromServices] IImportDocumentsService import)
        {
            if (!EstEspaceSpecialise)
                return NotFound();
            if (await ImportForbiddenAsync(import) is { } importRefus) return importRefus;

            var employeCourant = await RecupererEmployeCourantAsync();
            if (employeCourant == null)
                return Forbid();

            ResultatExecutionImportViewModel execution;
            try
            {
                execution = await import.ImporterDossierAsync(
                    sousDossier, TypeImposeId!.Value, employeCourant.Id, recursif,
                    directionParDefaut, categorieParDefaut);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Import from the file server failed.");
                await _audit.JournaliserAsync(employeCourant, TypeActionAudit.ImportationDocuments,
                    TypeImposeNom!, "Échec de l'importation depuis le serveur de fichiers (détail dans le journal technique).",
                    ResultatAudit.Echec);
                TempData["Erreur"] = "L'importation n'a pas pu aboutir. " + IncidentReference();
                return RedirectToAction(nameof(Importer));
            }

            // Only the sub-folder is recorded: the physical root of the file server is not audit material.
            string origine = string.IsNullOrWhiteSpace(sousDossier) ? "racine" : sousDossier;

            await _audit.JournaliserAsync(employeCourant, TypeActionAudit.ImportationDocuments,
                TypeImposeNom!,
                $"Importation depuis le serveur de fichiers ({origine}) : {execution.NombreImportes} document(s) importé(s), "
                + $"{execution.NombreEchecs} échec(s)."
                + (execution.Messages.Count == 0 ? "" : " " + string.Join(" ", execution.Messages)),
                execution.NombreImportes > 0 ? ResultatAudit.Succes : ResultatAudit.Echec);

            if (execution.NombreImportes > 0)
            {
                TempData["Message"] =
                    $"Importation terminée : {execution.NombreImportes} document(s) intégré(s) depuis le serveur de fichiers, "
                    + "avec leur référence historique."
                    + (execution.NombreEchecs > 0 ? $" {execution.NombreEchecs} fichier(s) n'ont pas pu être enregistrés." : "");
            }
            else
            {
                TempData["Erreur"] =
                    "Aucun document n'a été importé : tout était déjà présent, ou les informations retrouvées sont incomplètes.";
            }

            return RedirectToAction(nameof(Index));
        }

        [HttpGet]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> TelechargerModeleImport()
        {
            if (!EstEspaceSpecialise)
                return NotFound();
            if (await ImportForbiddenAsync() is { } importRefus) return importRefus;

            string csv =
                "Reference;Titre;Categorie;Direction;Date;Statut;Auteur;CheminFichier;Visibilite\r\n" +
                "REF-HIST-001;Exemple de titre;Autre;JUR;15/03/2018;En ligne;;procedures/exemple.pdf;JUR|AUD\r\n";
            byte[] octets = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray();
            string nom = $"modele_import_{NomExport()}.csv";
            return File(octets, "text/csv; charset=utf-8", nom);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        [RequestSizeLimit(ged_banque.Infrastructure.UploadLimits.RequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = ged_banque.Infrastructure.UploadLimits.MultipartBytes)]
        public async Task<IActionResult> AnalyserImport(IFormFile? fichierSource, [FromServices] IImportDocumentsService import)
        {
            if (!EstEspaceSpecialise)
                return NotFound();
            if (await ImportForbiddenAsync(import) is { } importRefus) return importRefus;

            ConfigurerRetourImport();
            var vm = await ConstruireVmImportAsync(import);

            if (fichierSource == null || fichierSource.Length == 0)
            {
                ModelState.AddModelError(nameof(fichierSource), "Choisissez un fichier CSV à analyser.");
                return VueDocuments("Importer", vm);
            }

            string extension = Path.GetExtension(fichierSource.FileName);
            if (!string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
            {
                ModelState.AddModelError(nameof(fichierSource), "Le fichier source doit être un CSV.");
                return VueDocuments("Importer", vm);
            }

            try
            {
                string cheminTemp = await import.EnregistrerSourceAsync(fichierSource);
                vm.IdentifiantImport = import.IdentifiantImport(cheminTemp);
                vm.NomFichierSource = fichierSource.FileName;
                vm.Analyse = await import.AnalyserAsync(cheminTemp, TypeImposeId!.Value);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Analysing the import file failed.");
                ModelState.AddModelError(string.Empty, "Impossible d'analyser le fichier. Vérifiez son format. " + IncidentReference());
            }

            return VueDocuments("Importer", vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> ConfirmerImport(Guid? identifiantImport, [FromServices] IImportDocumentsService import)
        {
            if (!EstEspaceSpecialise)
                return NotFound();
            if (await ImportForbiddenAsync(import) is { } importRefus) return importRefus;

            var employeCourant = await RecupererEmployeCourantAsync();
            if (employeCourant == null)
                return Forbid();

            // The path is resolved HERE from the import id: what the browser sends can only designate a file this application saved.
            string? cheminSourceTemporaire = identifiantImport is { } identifiant ? import.ResoudreSource(identifiant) : null;
            if (cheminSourceTemporaire is null)
            {
                TempData["Erreur"] = "La source d'analyse n'est plus disponible. Recommencez l'analyse.";
                return RedirectToAction(nameof(Importer));
            }

            ResultatExecutionImportViewModel execution;
            try
            {
                execution = await import.ImporterLignesValidesAsync(
                    cheminSourceTemporaire, TypeImposeId!.Value, employeCourant.Id);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Historical document import failed.");
                await _audit.JournaliserAsync(employeCourant, TypeActionAudit.ImportationDocuments,
                    TypeImposeNom!, "Échec de l'importation (détail dans le journal technique).", ResultatAudit.Echec);
                TempData["Erreur"] = "L'importation n'a pas pu aboutir. " + IncidentReference();
                return RedirectToAction(nameof(Importer));
            }

            var resultatAudit = execution.NombreImportes > 0 ? ResultatAudit.Succes : ResultatAudit.Echec;
            string details =
                $"{execution.NombreImportes} document(s) importé(s), {execution.NombreEchecs} échec(s) à l'écriture."
                + (execution.Messages.Count == 0 ? "" : " " + string.Join(" ", execution.Messages));

            await _audit.JournaliserAsync(employeCourant, TypeActionAudit.ImportationDocuments,
                TypeImposeNom!, details, resultatAudit);

            if (execution.NombreImportes > 0)
            {
                TempData["Message"] =
                    $"Importation terminée : {execution.NombreImportes} document(s) importé(s) avec leur référence historique."
                    + (execution.NombreEchecs > 0 ? $" {execution.NombreEchecs} ligne(s) n'ont pas pu être enregistrées." : "");
            }
            else
            {
                TempData["Erreur"] = "Aucune ligne n'a été importée. Corrigez le fichier puis relancez l'analyse.";
            }

            return RedirectToAction(nameof(Index));
        }

        private void ConfigurerRetourImport()
        {
            ViewData["BackController"] = ControllerContext.ActionDescriptor.ControllerName;
            ViewData["BackAction"] = nameof(Index);
            ViewData["BackLabel"] = TitreListe;
        }

        public Task<IActionResult> Details(Guid id, [FromServices] IArchiveZipService archives,
            [FromServices] IPublicationAnnouncementService announcements)
            => RenderDetailsAsync(id, archives, announcements, postedAnnouncement: null, recordConsultation: true);

        // The fiche. "postedAnnouncement" is the notification form the user just sent with an error: the fiche is shown again
        // with that form open (and without a second consultation entry in the audit).
        private async Task<IActionResult> RenderDetailsAsync(Guid id, IArchiveZipService archives,
            IPublicationAnnouncementService announcements, PublicationAnnouncementViewModel? postedAnnouncement, bool recordConsultation)
        {
            var document = await _context.Documents
                .Include(d => d.Direction)
                .Include(d => d.Categorie)
                .Include(d => d.TypeDocument)
                .Include(d => d.Employe)
                .Include(d => d.Versions)
                .Include(d => d.DirectionsAutorisees)
                .FirstOrDefaultAsync(d => d.Id == id);

            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            switch (await _access.EvaluateAsync(subject, document.Id))
            {
                case DocumentAccess.NotFound:
                    return await HiddenDocumentAsync(document, "la fiche du document");
                case DocumentAccess.ArchiveRequestRequired:
                    return await ArchiveAccessRequiredAsync(subject, document);
            }

            // Opening the document reads the notification of its publication (the number on the bell and on its space goes down).
            if (subject.EmployeId is { } readerId)
                await Notifications.MarkDocumentReadAsync(readerId, document.Id);

            if (recordConsultation)
            {
                var employeConsultation = await RecupererEmployeCourantAsync();
                await _audit.JournaliserAsync(employeConsultation, TypeActionAudit.ConsultationDocument,
                    document.Reference, $"Consultation de la fiche « {document.Titre} ».", documentId: document.Id);
            }

            ViewData["EspaceSpecialise"] = EstEspaceSpecialise;

            // Traçabilité : dans quel(s) ZIP ce document se trouve-t-il, et sous quel nom ? Les chemins du
            // serveur de fichiers ne sont montrés qu'aux administrateurs et à l'Éditeur de la direction du document.
            bool mayManage = subject.IsAdmin || (subject.IsEditor && document.DirectionId == subject.DirectionId);
            // Human resources publish new versions of the types they manage, but neither archive nor see the ZIP entries.
            bool humanResourcesManage = subject.IsHumanResources && document.TypeDocument.ManagedByHumanResources;
            ViewData["PeutModifier"] = mayManage; // buttons only; every action re-checks (GuardEditAsync)
            ViewData["PeutPublierVersion"] = mayManage || humanResourcesManage || subject.IsEditor;
            ViewData["PeutTelecharger"] = _access.MayDownload(subject); // an agent only previews
            ViewData["PeutVoirHistorique"] = _access.MayViewHistory(subject, document.DirectionId, document.TypeDocument.ManagedByHumanResources); // Q10
            ViewData["EntreesArchiveZip"] = mayManage
                ? await archives.RetrouverEntreesParDocumentAsync(document.Id)
                : new List<EntreeArchiveZip>();

            // Whoever may publish a version may also notify by e-mail, from the fiche itself (a panel that opens over the page).
            if (ViewData["PeutPublierVersion"] is true)
            {
                var draft = await announcements.DraftAsync(document); // from the document already loaded: no second read of it
                if (draft is { Refusal: null })
                {
                    var form = postedAnnouncement ?? new PublicationAnnouncementViewModel { DocumentId = document.Id, Subject = draft.Subject, Body = draft.Body };
                    form.FromDetails = true;
                    FillAnnouncement(form, draft);
                    ViewData["AnnouncementForm"] = form;
                    ViewData["AnnouncementFormOpen"] = postedAnnouncement != null;
                }
            }

            return VueDocuments("Details", document);
        }

        // POST /Documents/DemandeAcces -> un Agent Bancaire soumet une demande de consultation

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DemandeAcces(
            AccesArchiveViewModel vm,
            [FromServices] IRecuperationArchiveService recuperation,
            [FromServices] INotificationService notifications)
        {
            var document = await _context.Documents
                .Include(d => d.TypeDocument)
                .FirstOrDefaultAsync(d => d.Id == vm.DocumentId);
            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            switch (await _access.EvaluateAsync(subject, document.Id))
            {
                case DocumentAccess.NotFound:
                    return await HiddenDocumentAsync(document, "la demande d'accès au document");
                case DocumentAccess.Granted:
                    // Not archived, or the subject opens it directly (administrator, editor of its direction): no request.
                    return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            var employeCourant = await RecupererEmployeCourantAsync();
            if (employeCourant == null) return Forbid();

            if (!ModelState.IsValid)
            {
                vm.DocumentId = document.Id;
                vm.Reference = document.Reference;
                vm.Titre = document.Titre;
                return VueDocuments("AccesArchiveRequis", vm);
            }

            var creation = await recuperation.CreerDemandeAsync(document.Id, employeCourant.Id, vm.Motif);
            switch (creation.Resultat)
            {
                case ResultatCreationDemande.DejaEnAttente:
                    TempData["Info"] = "Une demande de consultation est déjà en attente pour ce document.";
                    return RedirectToAction(nameof(Details), new { id = document.Id });
                case ResultatCreationDemande.DelaiApresRefus:
                    TempData["Erreur"] = "Votre précédente demande pour ce document a été refusée. "
                        + $"Vous pourrez en soumettre une nouvelle à partir du {creation.PossibleApres:dd/MM/yyyy à HH:mm}.";
                    return RedirectToAction(nameof(Details), new { id = document.Id });
                case ResultatCreationDemande.TropDeDemandesEnAttente:
                    TempData["Erreur"] = "Vous avez trop de demandes en attente. Patientez le temps qu'elles soient traitées.";
                    return RedirectToAction(nameof(Details), new { id = document.Id });
                case ResultatCreationDemande.LimiteJournaliereAtteinte:
                    TempData["Erreur"] = "Vous avez atteint le nombre maximal de demandes pour aujourd'hui. Réessayez demain.";
                    return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            var demande = creation.Demande!;

            // Les administrateurs sont prévenus dans l'application et par courriel. Un
            // échec de notification ne doit pas faire perdre la demande, déjà enregistrée.
            try
            {
                await notifications.NotifierNouvelleDemandeAsync(demande.Id);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Administrators could not be notified of access request {Number}.", demande.Numero);
                await JournaliserAnomalieAsync(TypeAnomalie.AccesNonAutorise,
                    $"Notification des administrateurs impossible pour la demande n° {demande.Numero} (détail dans le journal technique).",
                    document.Id);
            }

            await _audit.JournaliserAsync(employeCourant, TypeActionAudit.DemandeAccesSoumise,
                document.Reference, $"Motif : « {vm.Motif} ».", documentId: document.Id);

            TempData["Message"] = "Votre demande de consultation a été envoyée à l'administrateur.";
            return RedirectToAction(nameof(Details), new { id = document.Id });
        }


        // Entering the page IS reading the decisions: they are marked as read as the page is built (no button to click). The
        // sidebar badge and the bell are drawn after the action, so they already show the new counts on this very page.
        public async Task<IActionResult> MesDemandes()
        {
            var employeCourant = await RecupererEmployeCourantAsync();
            if (employeCourant == null) return Forbid();

            await _context.DemandesAcces
                .Where(da => da.DemandeurId == employeCourant.Id && da.Statut != StatutDemandeAcces.EnAttente && !da.NotificationLue)
                .ExecuteUpdateAsync(s => s.SetProperty(da => da.NotificationLue, true));
            await Notifications.MarkDecisionsReadAsync(employeCourant.Id); // the bell tells the same story as the badge of the menu

            var demandes = await _context.DemandesAcces
                .Include(da => da.Document)
                .Include(da => da.TraitePar)
                .Include(da => da.ArchiveZip)
                .Where(da => da.DemandeurId == employeCourant.Id)
                .OrderByDescending(da => da.DateDemande)
                .ToListAsync();

            // A document that became blocked or inactive (or restricted) since the request no longer shows its
            // title here: the request stays listed, the document does not leak.
            var subject = await _currentUser.GetSubjectAsync();
            var documentIds = demandes.Select(da => da.DocumentId).Distinct().ToList();
            var accessibleIds = subject == null
                ? new HashSet<Guid>()
                : (await _access.FilterVisible(subject, _context.Documents.AsNoTracking().Where(d => documentIds.Contains(d.Id)))
                    .Select(d => d.Id).ToListAsync()).ToHashSet();

            var vm = demandes.Select(da => new MesDemandesItemViewModel
            {
                DocumentAccessible = accessibleIds.Contains(da.DocumentId),
                DemandeId = da.Id,
                Numero = da.Numero,
                NomArchiveZip = da.ArchiveZip?.NomFichier,
                NomFichierDansZip = da.NomFichierDansZip,
                DateMiseADisposition = da.DateMiseADisposition,
                DateExpirationAcces = da.DateExpirationAcces,
                CopieDisponible = da.AccesTemporaireValide(_time.GetLocalNow().DateTime),
                AccesExpire = da.Statut == StatutDemandeAcces.Acceptee
                              && da.DateExpirationAcces.HasValue
                              && da.DateExpirationAcces.Value <= _time.GetLocalNow().DateTime,
                DocumentId = da.DocumentId,
                DocumentReference = da.Document.Reference,
                DocumentTitre = accessibleIds.Contains(da.DocumentId) ? da.Document.Titre : string.Empty,
                DateDemande = da.DateDemande,
                Motif = da.Motif,
                Statut = da.Statut,
                DateTraitement = da.DateTraitement,
                TraitePar = da.TraitePar == null ? null : $"{da.TraitePar.Prenom} {da.TraitePar.Nom}"
            }).ToList();

            ViewData["PeutTelecharger"] = subject != null && _access.MayDownload(subject);
            return VueDocuments("MesDemandes", vm);
        }



        // --- Consultation d'un document archivé via une demande acceptée ------------------
        // Le fichier servi est la COPIE TEMPORAIRE extraite du ZIP au moment de
        // l'acceptation. Le flux transite toujours par l'application : le chemin du serveur
        // de fichiers n'est jamais exposé et le demandeur n'a aucun accès au partage réseau.

        // GET /Documents/TelechargerCopieDemande?demandeId=...
        public async Task<IActionResult> TelechargerCopieDemande(
            Guid demandeId, [FromServices] IRecuperationArchiveService recuperation)
        {
            var (erreur, demande) = await ChargerDemandeAccepteeAsync(demandeId);
            if (erreur != null) return erreur;

            var lecteur = await _currentUser.GetSubjectAsync();
            if (lecteur == null || !_access.MayDownload(lecteur))
            {
                TempData["Erreur"] = DownloadRefusedMessage;
                return RedirectToAction(nameof(MesDemandes));
            }

            var (erreurCopie, chemin) = await ChargerCopieTemporaireAsync(demande!, recuperation);
            if (erreurCopie != null) return erreurCopie;

            string nomTelecharge = Path.GetFileName(chemin!);

            // Streamed (never loaded whole in memory), range requests allowed; every read is in the journal (ReadAudit).
            await ReadAuditRecorder.RecordAsync(await RecupererEmployeCourantAsync(), TypeActionAudit.TelechargementDocument,
                demande!.Document.Reference, $"Téléchargement de la copie temporaire (demande n° {demande.Numero}).",
                demande.DocumentId, ReadAudit.StartsANewRead(Request.Headers.Range, Request.Headers.IfRange));

            return ServedFile.Download(_stockage.OuvrirLecture(chemin!), ObtenirTypeMime(chemin!), nomTelecharge);
        }

        // GET /Documents/ConsulterCopieDemande?demandeId=... -> affichage en ligne (PDF, image).
        public async Task<IActionResult> ConsulterCopieDemande(
            Guid demandeId, [FromServices] IRecuperationArchiveService recuperation)
        {
            var (erreur, demande) = await ChargerDemandeAccepteeAsync(demandeId);
            if (erreur != null) return erreur;

            var (erreurCopie, chemin) = await ChargerCopieTemporaireAsync(demande!, recuperation);
            if (erreurCopie != null) return erreurCopie;

            string typeMime = ObtenirTypeMime(chemin!);
            if (!ServedFile.IsDisplayable(typeMime))
                return await TelechargerCopieDemande(demandeId, recuperation);

            await ReadAuditRecorder.RecordAsync(await RecupererEmployeCourantAsync(), TypeActionAudit.ConsultationDocument,
                demande!.Document.Reference, $"Consultation de la copie temporaire (demande n° {demande.Numero}).",
                demande.DocumentId, ReadAudit.StartsANewRead(Request.Headers.Range, Request.Headers.IfRange));

            return ServedFile.Display(this, _stockage.OuvrirLecture(chemin!), typeMime); // nosniff comes from the security-headers middleware
        }

        // Charge la demande en vérifiant qu'elle appartient bien à l'utilisateur courant et
        // qu'elle est toujours acceptée (une révocation coupe l'accès immédiatement).
        private async Task<(IActionResult? Erreur, DemandeAccesDocument? Demande)>
            ChargerDemandeAccepteeAsync(Guid demandeId)
        {
            var demande = await _context.DemandesAcces
                .Include(da => da.Document)
                .Include(da => da.ArchiveZip)
                .FirstOrDefaultAsync(da => da.Id == demandeId);

            if (demande == null) return (NotFound(), null);

            // Checked on EVERY call (never cached): the requester is the signed-in user, the request is accepted
            // and not expired, and the document is still archived, active, not blocked and visible to them.
            // Administrators get no exemption here: the copy belongs to the requester.
            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return (Challenge(), null);

            if (subject.EmployeId == null || demande.DemandeurId != subject.EmployeId)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.AccesNonAutorise,
                    $"Tentative d'accès à la copie temporaire d'une demande d'un autre utilisateur ({demande.Document.Reference}).",
                    demande.DocumentId);
                return (NotFound(), null);
            }

            // A request that is not accepted, has no dates (legacy data, invalid until 1.9) or whose
            // availability period is over gives no access, even if the file lingers a few minutes.
            if (!demande.AccesTemporaireValide(_time.GetLocalNow().DateTime))
            {
                bool expired = demande.Statut == StatutDemandeAcces.Acceptee;
                await JournaliserAnomalieAsync(
                    expired ? TypeAnomalie.DocumentObsolete : TypeAnomalie.AccesNonAutorise,
                    expired
                        ? $"Tentative d'accès à « {demande.Document.Reference} » après expiration de la mise à disposition (demande n° {demande.Numero})."
                        : $"Tentative d'accès à « {demande.Document.Reference} » via une demande non valide (demande n° {demande.Numero}).",
                    demande.DocumentId);

                TempData["Erreur"] = expired
                    ? "La période de mise à disposition de ce document est terminée. Soumettez une nouvelle demande si vous en avez encore besoin."
                    : "Cette demande ne donne pas accès au document.";
                return (RedirectToAction(nameof(MesDemandes)), null);
            }

            bool stillArchivedAndVisible = await _access
                .FilterVisible(subject, _context.Documents.AsNoTracking()
                    .Where(d => d.Id == demande.DocumentId && d.Statut == StatutDocument.Archive && !d.EstBloque))
                .AnyAsync();
            if (!stillArchivedAndVisible)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.AccesNonAutorise,
                    $"Accès à la copie temporaire refusé : « {demande.Document.Reference} » n'est plus archivé ou visible pour le demandeur (demande n° {demande.Numero}).",
                    demande.DocumentId);
                return (NotFound(), null);
            }

            return (null, demande);
        }

        // Récupère le chemin de la copie temporaire, en la ré-extrayant si le dossier
        // temporaire a été purgé entre-temps.
        private async Task<(IActionResult? Erreur, string? Chemin)> ChargerCopieTemporaireAsync(
            DemandeAccesDocument demande, IRecuperationArchiveService recuperation)
        {
            try
            {
                return (null, await recuperation.ObtenirCopieTemporaireAsync(demande));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Temporary copy unavailable for access request {Number}.", demande.Numero);
                await JournaliserAnomalieAsync(TypeAnomalie.DocumentObsolete,
                    $"Copie temporaire indisponible pour « {demande.Document.Reference} » (détail dans le journal technique).",
                    demande.DocumentId);

                TempData["Erreur"] =
                    "Le document n'a pas pu être récupéré depuis les archives. L'administrateur a été informé.";
                return (RedirectToAction(nameof(MesDemandes)), null);
            }
        }

        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> Create()
        {
            return VueDocuments("Create", await ConstruireViewModelAvecListes(new CreateDocumentViewModel()));
        }

        // POST /Documents/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        [RequestSizeLimit(ged_banque.Infrastructure.UploadLimits.RequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = ged_banque.Infrastructure.UploadLimits.MultipartBytes)]
        public async Task<IActionResult> Create(CreateDocumentViewModel vm)
        {
            await VerrouillerTypeSiEspaceAsync(vm);

            if (vm.Fichier == null || vm.Fichier.Length == 0)
            {
                ModelState.AddModelError(nameof(vm.Fichier), "Un fichier est obligatoire.");
            }
            else if (!EstExtensionAutorisee(vm.Fichier.FileName))
            {
                ModelState.AddModelError(nameof(vm.Fichier),
                    "Type de fichier non autorisé. Formats acceptés : PDF, Word, Excel, images, audio, vidéo.");
                await JournaliserAnomalieAsync(TypeAnomalie.FichierInterdit,
                    $"Tentative d'upload d'un fichier au format non autorisé : « {vm.Fichier.FileName} ».");
            }
            else if (await UploadGate.CheckAsync(vm.Fichier, null) is { } refus)
            {
                ModelState.AddModelError(nameof(vm.Fichier), refus);
            }
            else if (await ClientFingerprint.ErrorAsync(vm.EmpreinteClient, vm.Fichier.OpenReadStream) is { } empreinteRefusee)
            {
                ModelState.AddModelError(nameof(vm.Fichier), empreinteRefusee);
                if (ClientFingerprint.AnomalyFor(empreinteRefusee, vm.Fichier.FileName) is { } anomalie)
                    await JournaliserAnomalieAsync(TypeAnomalie.EmpreinteNonConforme, anomalie);
            }

            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();
            if (!subject.IsAdmin && !subject.IsEditor && !subject.IsHumanResources)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                    "Tentative de création d'un document sans rôle d'édition.");
                return Forbid();
            }

            // Human resources (without another publishing role) publish only the types they manage.
            bool humanResourcesOnly = subject.IsHumanResources && !subject.IsAdmin && !subject.IsEditor;
            bool publishesForAnyDirection = subject.IsAdmin || subject.IsEditor || (subject.IsHumanResources
                && await _context.TypesDocument.AnyAsync(t => t.Id == vm.TypeDocumentId && t.ManagedByHumanResources));
            if (humanResourcesOnly && !publishesForAnyDirection)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                    "Tentative de publication par les ressources humaines d'un type qu'elles ne gèrent pas.");
                return Forbid();
            }

            var employeCourant = await _currentUser.GetEmployeAsync();
            if (employeCourant == null)
            {
                TempData["Erreur"] = "Votre compte n'est rattaché à aucun employé : la création de document est impossible.";
                return RedirectToAction(nameof(Index));
            }

            // Administrators and editors choose the direction, and so do human resources on the types they manage.
            if (!publishesForAnyDirection) vm.DirectionId = employeCourant.DirectionId;

            bool directionValide = await _context.Directions.AnyAsync(d => d.Id == vm.DirectionId);
            bool typeValide = await _context.TypesDocument.AnyAsync(t => t.Id == vm.TypeDocumentId);
            // The category must belong to the chosen type.
            bool categorieValide = await _context.Categories
                .AnyAsync(c => c.Id == vm.CategorieId && c.TypeDocumentId == vm.TypeDocumentId);
            if (!directionValide || !categorieValide || !typeValide)
            {
                ModelState.AddModelError(string.Empty,
                    "Classification invalide : vérifiez la Direction, la Catégorie et le Type de document sélectionnés.");
            }

            // Si le document n'est pas visible par tous, au moins un groupe doit être sélectionné,
            var idsAutorises = (vm.DirectionsAutoriseesIds ?? new List<Guid>()).Distinct().ToList();
            if (!vm.VisibleParTous && idsAutorises.Count == 0)
            {
                ModelState.AddModelError(nameof(vm.DirectionsAutoriseesIds),
                    "Sélectionnez au moins un groupe, ou cochez \"Visible par tous\".");
            }

            // Every authorized direction must exist (a forged id must not be silently dropped).
            if (!vm.VisibleParTous && idsAutorises.Count > 0
                && await _context.Directions.CountAsync(d => idsAutorises.Contains(d.Id)) != idsAutorises.Count)
            {
                ModelState.AddModelError(nameof(vm.DirectionsAutoriseesIds), "Un des groupes sélectionnés n'existe pas.");
            }

            if (!ModelState.IsValid)
            {
                return VueDocuments("Create", await ConstruireViewModelAvecListes(vm));
            }

            // A restricted document must stay visible to its author's direction, otherwise the editor
            // would lose sight of what they just published.
            if (!vm.VisibleParTous && !subject.IsAdmin && subject.IsEditor && !idsAutorises.Contains(employeCourant.DirectionId))
                idsAutorises.Add(employeCourant.DirectionId);

            var document = new Document
            {
                Reference = string.Empty, // attributed inside the creation transaction, below
                Titre = vm.Titre,
                DatePublication = _time.GetLocalNow().DateTime,
                EstActif = true,
                EmployeId = employeCourant.Id,
                DirectionId = vm.DirectionId,
                CategorieId = vm.CategorieId,
                TypeDocumentId = vm.TypeDocumentId,
                VisibleParTous = vm.VisibleParTous
            };

            if (!vm.VisibleParTous)
            {
                var directionsChoisies = await _context.Directions
                    .Where(d => idsAutorises.Contains(d.Id))
                    .ToListAsync();

                foreach (var direction in directionsChoisies)
                    document.DirectionsAutorisees.Add(direction);
            }

            // 1. The file first (the document id is known in advance), BEFORE any transaction: a long copy never holds a lock.
            string cheminFichier = await _stockage.EnregistrerAsync(vm.Fichier!, EspaceStockage.Documents, document.Id.ToString());
            string sha256 = await ComputeSha256Async(vm.Fichier!);

            document.Versions.Add(new VersionDocument
            {
                NumeroVersion = 1,
                DateDebutValidite = _time.GetLocalNow().DateTime,
                DateFinValidite = null,
                CheminFichier = cheminFichier,
                EstActive = true,
                Sha256 = sha256,
                SizeBytes = vm.Fichier!.Length
            });
            document.LastPublishedAt = _time.GetLocalNow().DateTime;

            // 2. One short transaction: the reference (the number counter joins it) and the insertion commit together. On any
            // failure the counter is rolled back (no hole in the numbers), the copied file is deleted and the document
            // leaves the tracker.
            string reference;
            try
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
                reference = await _generateurReference.GenererAsync(vm.TypeDocumentId);
                document.Reference = reference;
                _context.Documents.Add(document);
                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (Exception ex)
            {
                var ajoutes = _context.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList();
                foreach (var entree in ajoutes.Where(e => e.Entity is not Document)) entree.State = EntityState.Detached; // dependents first
                foreach (var entree in ajoutes.Where(e => e.Entity is Document)) entree.State = EntityState.Detached;
                _stockage.Supprimer(cheminFichier);
                _stockage.SupprimerDossierParentSiVide(cheminFichier);

                // The reference generator refuses a type without a code: a form error, not a crash.
                if (ex is InvalidOperationException)
                {
                    Logger.LogError(ex, "Document creation failed for type {TypeId}.", vm.TypeDocumentId);
                    ModelState.AddModelError(nameof(vm.TypeDocumentId), "Ce type de document ne permet pas de générer une référence. " + IncidentReference());
                    return VueDocuments("Create", await ConstruireViewModelAvecListes(vm));
                }

                // Anything else (database error, lock timeout): audited with no document id (the row never existed), then the
                // global filters show the French message.
                await _audit.JournaliserAsync(employeCourant, TypeActionAudit.CreationDocument,
                    vm.Titre, "Échec de la création du document (détail dans le journal technique).", ResultatAudit.Echec, documentId: null);
                throw;
            }

            await _audit.JournaliserAsync(employeCourant, TypeActionAudit.CreationDocument,
                document.Reference, $"Document « {document.Titre} » créé.", documentId: document.Id);

            // Everybody who may see the new document finds it on the bell and on the badge of its space (never fails the publication).
            await Notifications.NotifyPublicationAsync(document.Id, employeCourant?.Id);

            TempData["Message"] = $"{MessageSuccesPublication} Référence attribuée : {reference}.";
            TempData["AnnouncementDocumentId"] = document.Id.ToString();
            return RedirectToAction(nameof(Index));
        }

        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> PublierNouvelleVersion(Guid id)
        {
            var document = await _context.Documents
                .Include(d => d.Versions)
                .Include(d => d.TypeDocument)
                .FirstOrDefaultAsync(d => d.Id == id);

            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var refus = await GuardEditAsync(document, "publication d'une nouvelle version");
            if (refus != null) return refus;

            if (document.Statut == StatutDocument.Archive)
            {
                TempData["Erreur"] = "Ce document est archivé : réactivez-le avant de publier une nouvelle version.";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            var versionActive = document.Versions.FirstOrDefault(v => v.EstActive);

            return VueDocuments("PublierNouvelleVersion", new PublierVersionViewModel
            {
                DocumentId = document.Id,
                Reference = document.Reference,
                Titre = document.Titre,
                NumeroVersionActuelle = versionActive?.NumeroVersion ?? document.Versions.Count
            });
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        [RequestSizeLimit(ged_banque.Infrastructure.UploadLimits.RequestBytes)]
        [RequestFormLimits(MultipartBodyLengthLimit = ged_banque.Infrastructure.UploadLimits.MultipartBytes)]
        public async Task<IActionResult> PublierNouvelleVersion(PublierVersionViewModel vm)
        {
            var document = await _context.Documents
                .Include(d => d.Versions)
                .Include(d => d.TypeDocument)
                .FirstOrDefaultAsync(d => d.Id == vm.DocumentId);

            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var refus = await GuardEditAsync(document, "publication d'une nouvelle version");
            if (refus != null) return refus;

            if (document.Statut == StatutDocument.Archive)
            {
                TempData["Erreur"] = "Ce document est archivé : réactivez-le avant de publier une nouvelle version.";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            if (vm.Fichier == null || vm.Fichier.Length == 0)
            {
                ModelState.AddModelError(nameof(vm.Fichier), "Un fichier est obligatoire pour publier une nouvelle version.");
            }
            else if (!EstExtensionAutorisee(vm.Fichier.FileName))
            {
                ModelState.AddModelError(nameof(vm.Fichier),
                    "Type de fichier non autorisé. Formats acceptés : PDF, Word, Excel, images, audio, vidéo.");
                await JournaliserAnomalieAsync(TypeAnomalie.FichierInterdit,
                    $"Tentative d'upload d'un fichier au format non autorisé : « {vm.Fichier.FileName} ».", document.Id);
            }
            else if (await UploadGate.CheckAsync(vm.Fichier, document.Id) is { } fichierRefuse)
            {
                ModelState.AddModelError(nameof(vm.Fichier), fichierRefuse);
            }
            else if (await ClientFingerprint.ErrorAsync(vm.EmpreinteClient, vm.Fichier.OpenReadStream) is { } empreinteRefusee)
            {
                ModelState.AddModelError(nameof(vm.Fichier), empreinteRefusee);
                if (ClientFingerprint.AnomalyFor(empreinteRefusee, vm.Fichier.FileName) is { } anomalie)
                    await JournaliserAnomalieAsync(TypeAnomalie.EmpreinteNonConforme, anomalie, document.Id);
            }

            if (!ModelState.IsValid)
            {
                vm.Reference = document.Reference;
                vm.Titre = document.Titre;
                vm.NumeroVersionActuelle = document.Versions.FirstOrDefault(v => v.EstActive)?.NumeroVersion ?? document.Versions.Count;
                return VueDocuments("PublierNouvelleVersion", vm);
            }


            var versionActive = document.Versions.FirstOrDefault(v => v.EstActive);
            DateTime maintenant = _time.GetLocalNow().DateTime;
            if (versionActive != null)
            {
                versionActive.EstActive = false;
                versionActive.DateFinValidite = maintenant;
            }


            string cheminFichier = await _stockage.EnregistrerAsync(vm.Fichier!, EspaceStockage.Documents, document.Id.ToString());
            int prochainNumero = document.Versions.Count == 0 ? 1 : document.Versions.Max(v => v.NumeroVersion) + 1;

            _context.Versions.Add(new VersionDocument
            {
                DocumentId = document.Id,
                NumeroVersion = prochainNumero,
                DateDebutValidite = maintenant,
                DateFinValidite = null,
                CheminFichier = cheminFichier,
                EstActive = true,
                Sha256 = await ComputeSha256Async(vm.Fichier!),
                SizeBytes = vm.Fichier!.Length
            });
            document.LastPublishedAt = maintenant; // touches the row: the row-version check is effective

            await _context.SaveChangesAsync();

            var employePublication = await RecupererEmployeCourantAsync();
            await _audit.JournaliserAsync(employePublication, TypeActionAudit.PublicationVersion,
                document.Reference, $"Publication de la version v{prochainNumero}.", documentId: document.Id);

            await Notifications.NotifyPublicationAsync(document.Id, employePublication?.Id, prochainNumero);

            TempData["Message"] = $"Nouvelle version (v{prochainNumero}) publiée avec succès. L'ancienne version (v{versionActive?.NumeroVersion ?? prochainNumero - 1}) est archivée.";
            TempData["AnnouncementDocumentId"] = document.Id.ToString();
            return RedirectToAction(nameof(Details), new { id = document.Id });
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Bloquer(Guid id)
        {
            var document = await _context.Documents
                .Include(d => d.TypeDocument)
                .FirstOrDefaultAsync(d => d.Id == id);
            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var refus = await GuardAdminAsync(document, "blocage");
            if (refus != null) return refus;

            document.EstBloque = true;
            await _context.SaveChangesAsync();
            await CloseRequestsAfterAsync(document.Id, "Document bloqué");

            var employeBlocage = await RecupererEmployeCourantAsync();
            await _audit.JournaliserAsync(employeBlocage, TypeActionAudit.BlocageDocument,
                document.Reference, "Document bloqué.", documentId: document.Id);

            TempData["Message"] = $"Le document « {document.Reference} » a été bloqué : il n'est plus accessible aux utilisateurs.";
            return RedirectToAction(nameof(Details), new { id = document.Id });
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Debloquer(Guid id)
        {
            var document = await _context.Documents
                .Include(d => d.TypeDocument)
                .FirstOrDefaultAsync(d => d.Id == id);
            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var refus = await GuardAdminAsync(document, "déblocage");
            if (refus != null) return refus;

            document.EstBloque = false;
            await _context.SaveChangesAsync();

            var employeDeblocage = await RecupererEmployeCourantAsync();
            await _audit.JournaliserAsync(employeDeblocage, TypeActionAudit.DeblocageDocument,
                document.Reference, "Document débloqué.", documentId: document.Id);

            TempData["Message"] = $"Le document « {document.Reference} » a été débloqué.";
            return RedirectToAction(nameof(Details), new { id = document.Id });
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Archiver(Guid id)
        {
            var document = await _context.Documents
                .Include(d => d.TypeDocument)
                .Include(d => d.Versions)
                .FirstOrDefaultAsync(d => d.Id == id);
            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var refus = await GuardArchiveAsync(document, "archivage");
            if (refus != null) return refus;

            if (document.Statut == StatutDocument.Archive)
            {
                TempData["Info"] = $"Le document « {document.Reference} » est déjà archivé.";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            // Déplace physiquement tous les fichiers de version vers l'espace Archives :
            // reflète sur le stockage la même distinction que Document.Statut, cohérent
            // avec un futur serveur de fichiers organisé en zones actives/archivées.
            // Si un fichier est introuvable ou verrouillé, on n'archive PAS le document :
            // un statut « Archivé » dont les fichiers n'ont pas suivi rendrait le document
            // inaccessible sans que personne ne s'en aperçoive.
            var erreurDeplacement = await DeplacerVersionsAsync(document, EspaceStockage.Archives);
            if (erreurDeplacement != null)
            {
                await _audit.JournaliserAsync(await RecupererEmployeCourantAsync(),
                    TypeActionAudit.ArchivageDocument, document.Reference,
                    $"Archivage abandonné : {erreurDeplacement}", ResultatAudit.Echec, document.Id);

                TempData["Erreur"] =
                    $"Le document « {document.Reference} » n'a pas été archivé : {erreurDeplacement}";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            document.Statut = StatutDocument.Archive;
            document.DateArchivage = _time.GetLocalNow().DateTime;
            document.ArchivedVia = ArchivedVia.Single;

            await SaveOrUndoMovesAsync();

            var employeArchivage = await RecupererEmployeCourantAsync();
            await _audit.JournaliserAsync(employeArchivage, TypeActionAudit.ArchivageDocument,
                document.Reference, "Document archivé.", documentId: document.Id);

            TempData["Message"] = $"Le document « {document.Reference} » a été archivé.";
            return RedirectToAction(nameof(Details), new { id = document.Id });
        }


        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT)]
        public async Task<IActionResult> Desarchiver(Guid id)
        {
            var document = await _context.Documents
                .Include(d => d.TypeDocument)
                .Include(d => d.Versions)
                .FirstOrDefaultAsync(d => d.Id == id);
            if (document == null) return NotFound();
            if (!AppartientAEspace(document)) return NotFound();

            var refus = await GuardArchiveAsync(document, "réactivation");
            if (refus != null) return refus;

            if (document.Statut != StatutDocument.Archive)
            {
                TempData["Info"] = $"Le document « {document.Reference} » n'est pas archivé.";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            var erreurReactivation = await DeplacerVersionsAsync(document, EspaceStockage.Documents);
            if (erreurReactivation != null)
            {
                await _audit.JournaliserAsync(await RecupererEmployeCourantAsync(),
                    TypeActionAudit.DesarchivageDocument, document.Reference,
                    $"Réactivation abandonnée : {erreurReactivation}", ResultatAudit.Echec, document.Id);

                TempData["Erreur"] =
                    $"Le document « {document.Reference} » n'a pas été réactivé : {erreurReactivation}";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            document.Statut = StatutDocument.EnCours;
            document.DateArchivage = null;
            document.ArchivedVia = ArchivedVia.None;

            await SaveOrUndoMovesAsync();
            await CloseRequestsAfterAsync(document.Id, "Document réactivé : il n'est plus archivé");

            var employeDesarchivage = await RecupererEmployeCourantAsync();
            await _audit.JournaliserAsync(employeDesarchivage, TypeActionAudit.DesarchivageDocument,
                document.Reference, "Document réactivé.", documentId: document.Id);

            TempData["Message"] = $"Le document « {document.Reference} » a été réactivé.";
            return RedirectToAction(nameof(Details), new { id = document.Id });
        }

        // POST /Documents/ConfirmerArchivageMasse -> étape intermédiaire OBLIGATOIRE : affiche
        // exactement les documents cochés, sans encore rien modifier en base, pour que
        // l'administrateur valide consciemment avant l'archivage définitif et irréversible
        // (au sens où les fichiers sont déplacés physiquement).
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT)]
        public async Task<IActionResult> ConfirmerArchivageMasse(List<Guid> documentsSelectionnes, ArchivageMasseViewModel? filtres)
        {
            if (!EstEspaceSpecialise) return RedirectToAction(nameof(Index));

            if (documentsSelectionnes == null || documentsSelectionnes.Count == 0)
            {
                TempData["Erreur"] = "Aucun document sélectionné.";
                return RedirectToAction(nameof(Index));
            }

            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            // The received ids are filtered again: a forged or stale selection cannot add a document the
            // subject may not change.
            var documents = await _access.FilterArchivable(subject, _context.Documents)
                .Include(d => d.Direction)
                .Include(d => d.Categorie)
                .Include(d => d.TypeDocument)
                .Include(d => d.Versions)
                .Where(d => documentsSelectionnes.Contains(d.Id)
                    && d.TypeDocumentId == TypeImposeId
                    && d.Statut == StatutDocument.EnCours)
                .ToListAsync();

            int ignored = documentsSelectionnes.Distinct().Count() - documents.Count;
            if (ignored > 0)
                TempData["Avertissement"] = $"{ignored} document(s) de la sélection ont été ignorés : ils ne sont plus archivables par vous.";

            if (documents.Count == 0) return RedirectToAction(nameof(Index));

            var vm = new ConfirmationArchivageMasseViewModel
            {
                EspaceSpecialise = true,
                TitrePage = $"Confirmer l'archivage — {TitreListe}",
                Filtres = filtres ?? new ArchivageMasseViewModel(), // travels on to the execution: it names the ZIP
                DocumentsSelectionnes = documents.Select(d => new DocumentArchivableViewModel
                {
                    Id = d.Id,
                    Reference = d.Reference,
                    Titre = d.Titre,
                    Direction = d.Direction.Nom,
                    Categorie = d.Categorie.Nom,
                    DatePublication = d.DatePublication,
                    DateDerniereVersion = d.Versions.Count > 0 ? d.Versions.Max(v => v.DateDebutValidite) : null
                }).ToList()
            };

            return VueDocuments("ConfirmerArchivageMasse", vm);
        }

        // The name of the ZIP of a mass archive: the space, the criteria of the filter that selected the documents, the date.
        private async Task<string> MassArchiveNameAsync(ArchivageMasseViewModel? filtres)
        {
            var parts = new List<string>();
            if (filtres != null)
            {
                if (!string.IsNullOrWhiteSpace(filtres.MotCle)) parts.Add($"mot cle {filtres.MotCle.Trim()}");
                if (filtres.DirectionId is { } directionId)
                {
                    string? direction = await _context.Directions.AsNoTracking().Where(d => d.Id == directionId).Select(d => d.Nom).FirstOrDefaultAsync();
                    if (direction != null) parts.Add($"Direction {direction}");
                }

                if (filtres.CategorieId is { } categorieId)
                {
                    string? categorie = await _context.Categories.AsNoTracking().Where(c => c.Id == categorieId).Select(c => c.Nom).FirstOrDefaultAsync();
                    if (categorie != null) parts.Add($"Categorie {categorie}");
                }

                if (filtres.DatePublicationAvant is { } before) parts.Add($"publie avant {before:yyyy-MM-dd}");
                if (filtres.AncienneteJoursMinimum is { } days) parts.Add($"anciennete {days} j");
            }

            return ArchiveNaming.MassArchiveBaseName(TitreListe, parts, _time.GetLocalNow().DateTime);
        }

        // POST /Documents/ExecuterArchivageMasse -> traitement réel, après confirmation.
        // Réutilise strictement la même logique que Archiver() unitaire (statut, date,
        // déplacement physique des fichiers), appliquée document par document, avec gestion
        // individuelle des erreurs : un fichier introuvable sur l'un ne doit jamais bloquer
        // l'archivage des autres.
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT)]
        public async Task<IActionResult> ExecuterArchivageMasse(
            List<Guid> documentsSelectionnes, ArchivageMasseViewModel? filtres, [FromServices] IArchiveZipService archives)
        {
            if (!EstEspaceSpecialise) return RedirectToAction(nameof(Index));

            if (documentsSelectionnes == null || documentsSelectionnes.Count == 0)
            {
                TempData["Erreur"] = "Aucun document sélectionné.";
                return RedirectToAction(nameof(Index));
            }

            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            // Filtered again at execution time (the selection travelled through the browser).
            var documents = await _access.FilterArchivable(subject, _context.Documents)
                .Include(d => d.TypeDocument)
                .Include(d => d.Versions)
                .Where(d => documentsSelectionnes.Contains(d.Id)
                    && d.TypeDocumentId == TypeImposeId
                    && d.Statut == StatutDocument.EnCours)
                .ToListAsync();

            int ignored = documentsSelectionnes.Distinct().Count() - documents.Count;
            if (documents.Count == 0)
            {
                TempData["Erreur"] = "Aucun document de la sélection n'est archivable par vous : rien n'a été archivé.";
                return RedirectToAction(nameof(Index));
            }

            int reussis = 0;
            var echecs = new List<string>();
            var documentsArchives = new List<Document>();

            foreach (var document in documents)
            {
                // Un échec (fichier verrouillé, introuvable, partage momentanément
                // injoignable) ne doit jamais empêcher l'archivage des autres documents de
                // la sélection : le document concerné reste « En cours » et est signalé.
                var erreur = await DeplacerVersionsAsync(document, EspaceStockage.Archives);
                if (erreur != null)
                {
                    echecs.Add($"{document.Reference} ({erreur})");
                    continue;
                }

                document.Statut = StatutDocument.Archive;
                document.DateArchivage = _time.GetLocalNow().DateTime;
                document.ArchivedVia = ArchivedVia.Mass;
                documentsArchives.Add(document);
                reussis++;
            }

            await _context.SaveChangesAsync();

            var employeCourant = await RecupererEmployeCourantAsync();

            // Génération du ZIP de l'opération : un seul ZIP pour tous les documents
            // archivés ici, déposé dans l'espace Archives du serveur de fichiers. Les
            // fichiers individuels restent en place : le ZIP s'ajoute à eux, il ne les
            // remplace pas, et aucune métadonnée ni version n'est perdue.
            ArchiveZip? archiveGeneree = null;
            IReadOnlyList<string> fichiersIgnores = Array.Empty<string>();
            string? echecArchive = null;

            if (documentsArchives.Count > 0)
            {
                try
                {
                    Guid? typeDocumentId = documentsArchives[0].TypeDocumentId;
                    var resultatArchive = await archives.CreerPourArchivageMasseAsync(
                        documentsArchives, typeDocumentId, employeCourant?.Id, baseName: await MassArchiveNameAsync(filtres));
                    archiveGeneree = resultatArchive.Archive;
                    fichiersIgnores = resultatArchive.FichiersIntrouvables;
                }
                catch (Exception ex)
                {
                    // L'archivage métier est déjà validé en base : on ne le défait pas pour
                    // un échec de compression, on le signale explicitement.
                    Logger.LogError(ex, "ZIP generation failed after a mass archive.");
                    echecArchive = "erreur lors de la compression (détail dans le journal technique).";
                }
            }

            string details = echecs.Count == 0
                ? $"{reussis} document(s) archivé(s) en masse."
                : $"{reussis} document(s) archivé(s), {echecs.Count} échec(s) : {string.Join("; ", echecs)}";
            if (ignored > 0)
                details += $" {ignored} document(s) de la sélection ignoré(s) (non archivables par cet utilisateur).";

            if (archiveGeneree != null)
            {
                details += $" Archive générée : {archiveGeneree.NomFichier} ({archiveGeneree.NombreFichiers} fichier(s)).";
                if (fichiersIgnores.Count > 0)
                    details += $" {fichiersIgnores.Count} fichier(s) introuvable(s) dans le stockage, exclu(s) de l'archive : {string.Join(", ", fichiersIgnores)}.";
            }
            else if (echecArchive != null)
            {
                details += $" ÉCHEC de génération du ZIP : {echecArchive}";
            }

            bool toutEstOk = echecs.Count == 0 && echecArchive == null && fichiersIgnores.Count == 0;

            await _audit.JournaliserAsync(employeCourant, TypeActionAudit.ArchivageMasse,
                archiveGeneree?.NomFichier ?? TitreListe, details,
                toutEstOk ? ResultatAudit.Succes : ResultatAudit.Echec);

            if (toutEstOk)
            {
                TempData["Message"] = archiveGeneree != null
                    ? $"{reussis} document(s) archivé(s) dans l'archive « {archiveGeneree.NomFichier} »."
                    : $"{reussis} document(s) archivé(s) avec succès.";
            }
            else if (echecArchive != null)
            {
                TempData["Erreur"] = $"{reussis} document(s) archivé(s), mais l'archive ZIP n'a pas pu être générée : {echecArchive}";
            }
            else if (fichiersIgnores.Count > 0)
            {
                TempData["Avertissement"] =
                    $"{reussis} document(s) archivé(s) dans « {archiveGeneree!.NomFichier} », mais {fichiersIgnores.Count} fichier(s) "
                    + $"étaient introuvables dans le stockage et n'y figurent pas : {string.Join(", ", fichiersIgnores)}.";
            }
            else
            {
                TempData["Message"] = $"{reussis} document(s) archivé(s), {echecs.Count} échec(s) — voir le journal d'audit pour le détail.";
            }

            if (ignored > 0)
                TempData["Info"] = $"{ignored} document(s) de la sélection ont été ignorés : ils ne sont pas archivables par vous.";

            return RedirectToAction(nameof(Index));
        }


        public async Task<IActionResult> Telecharger(Guid versionId)
        {
            var (resultat, version) = await ChargerVersionAvecControleAccesAsync(versionId);
            if (resultat != null) return resultat;

            // An agent previews, never downloads (the access checks above come first: a hidden document still answers 404).
            var lecteur = await _currentUser.GetSubjectAsync();
            if (lecteur == null || !_access.MayDownload(lecteur))
            {
                TempData["Erreur"] = DownloadRefusedMessage;
                return RedirectToAction(nameof(Details), new { id = version!.DocumentId });
            }

            string? lisible = await ResoudreCheminLisibleAsync(version!);
            if (lisible is null) return NotFound();
            ArgumentNullException.ThrowIfNull(version);

            string typeMime = ObtenirTypeMime(lisible);
            // The reference (possibly an old, non-conforming one) is cleaned before it becomes a file name.
            string nomTelecharge = $"{SafePaths.SanitizeFileNamePart(version.Document.Reference)}_v{version.NumeroVersion}{AllowedFileTypes.SafeExtension(lisible)}";

            await ReadAuditRecorder.RecordAsync(await RecupererEmployeCourantAsync(), TypeActionAudit.TelechargementDocument,
                version.Document.Reference, $"Téléchargement de la version v{version.NumeroVersion}.",
                version.DocumentId, ReadAudit.StartsANewRead(Request.Headers.Range, Request.Headers.IfRange));

            return ServedFile.Download(_stockage.OuvrirLecture(lisible), typeMime, nomTelecharge); // fileDownloadName -> force "attachment" automatiquement
        }


        public async Task<IActionResult> Previsualiser(Guid versionId)
        {
            var (resultat, version) = await ChargerVersionAvecControleAccesAsync(versionId);
            if (resultat != null) return resultat;

            string typeMime = ObtenirTypeMime(version!.CheminFichier);

            if (!ServedFile.IsDisplayable(typeMime))
            {
                return await Telecharger(versionId);
            }

            var vm = new PrevisualisationViewModel
            {
                DocumentId = version.DocumentId,
                VersionId = version.Id,
                Reference = version.Document.Reference,
                Titre = version.Document.Titre,
                NumeroVersion = version.NumeroVersion,
                EstImage = typeMime.StartsWith("image/"),
                EstArchivee = !version.EstActive
            };

            ViewData["PeutTelecharger"] = _access.MayDownload((await _currentUser.GetSubjectAsync())!);
            // The page is the start of a reading; its stream (the frame, a viewer's range requests) is covered by this line.
            await ReadAuditRecorder.RecordAsync(await RecupererEmployeCourantAsync(), TypeActionAudit.ConsultationDocument,
                version.Document.Reference, PreviewAuditDetails(version), version.DocumentId, startsANewRead: true);

            return VueDocuments("Previsualiser", vm);
        }

        private static string PreviewAuditDetails(VersionDocument version) => $"Prévisualisation de la version v{version.NumeroVersion}.";


        public async Task<IActionResult> PrevisualiserFlux(Guid versionId)
        {
            var (resultat, version) = await ChargerVersionAvecControleAccesAsync(versionId);
            if (resultat != null) return resultat;

            string? lisible = await ResoudreCheminLisibleAsync(version!);
            if (lisible is null) return NotFound();

            string typeMime = ObtenirTypeMime(lisible);
            if (!ServedFile.IsDisplayable(typeMime))
            {
                // Any other file leaves only through Telecharger (refused to agents, recorded). Someone who may not download
                // and asks for it here is recorded as an unauthorized access.
                var lecteur = await _currentUser.GetSubjectAsync();
                if (lecteur == null || !_access.MayDownload(lecteur))
                    await JournaliserAnomalieAsync(TypeAnomalie.AccesNonAutorise,
                        $"Tentative de lecture directe d'un fichier non affichable de « {version!.Document.Reference} » v{version.NumeroVersion}.",
                        version.DocumentId);
                return NotFound();
            }

            await ReadAuditRecorder.RecordAsync(await RecupererEmployeCourantAsync(), TypeActionAudit.ConsultationDocument,
                version!.Document.Reference, PreviewAuditDetails(version), version.DocumentId, startsANewRead: false);

            return ServedFile.Display(this, _stockage.OuvrirLecture(lisible), typeMime);
        }

        // Où lire le fichier d'une version : son chemin enregistré, sinon l'espace voisin (anomalie signalée, voir
        // IVersionFileResolver). Un fichier absent, VIDE ou dont la taille diffère de celle enregistrée (tronqué) n'est
        // jamais servi : anomalie signalée à l'administrateur, 404 pour l'utilisateur.
        private async Task<string?> ResoudreCheminLisibleAsync(VersionDocument version)
        {
            string? chemin = await HttpContext.RequestServices.GetRequiredService<IVersionFileResolver>()
                .ResolveAsync(version, version.Document.Reference);
            if (chemin is null) return null;

            long taille = _stockage.ObtenirTaille(chemin);
            if (taille == 0 || (version.SizeBytes.HasValue && version.SizeBytes.Value != taille))
            {
                await JournaliserAnomalieAsync(TypeAnomalie.IncoherenceStockage,
                    $"« {version.Document.Reference} » v{version.NumeroVersion} : fichier de taille anormale ({taille} octets, attendu {(version.SizeBytes?.ToString() ?? "non enregistré")}) : téléchargement refusé.",
                    version.DocumentId);
                return null;
            }

            return chemin;
        }

        // Détection du type MIME à partir de l'extension, réutilisée par Telecharger ET Previsualiser.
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
                ".xls" => "application/vnd.ms-excel",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".mp3" => "audio/mpeg",
                ".mp4" => "video/mp4",
                ".wav" => "audio/wav",
                _ => "application/octet-stream"
            };
        }

        // Centralise le contrôle d'accès pour le téléchargement ET la prévisualisation :

        private async Task<(IActionResult? Erreur, VersionDocument? Version)> ChargerVersionAvecControleAccesAsync(Guid versionId)
        {
            var version = await _context.Versions
                .Include(v => v.Document).ThenInclude(d => d.TypeDocument)
                .FirstOrDefaultAsync(v => v.Id == versionId);

            if (version == null) return (NotFound(), null);
            if (!AppartientAEspace(version.Document)) return (NotFound(), null);

            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return (Challenge(), null);

            var access = await _access.EvaluateAsync(subject, version.DocumentId);
            if (access == DocumentAccess.NotFound)
                return (await HiddenDocumentAsync(version.Document, "une version du document"), null);

            // The history of a document is open to everybody who may see the document (see MayViewHistory); the archive gate below
            // applies to every version alike.
            if (!version.EstActive && !_access.MayViewHistory(subject, version.Document.DirectionId, version.Document.TypeDocument.ManagedByHumanResources))
                return (await HiddenDocumentAsync(version.Document, "une ancienne version du document"), null);

            if (access == DocumentAccess.ArchiveRequestRequired)
                return (await ArchiveAccessRequiredAsync(subject, version.Document), null);

            // « Document expiré consulté »
            if (!version.EstActive)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.DocumentObsolete,
                    $"Consultation d'une version archivée (v{version.NumeroVersion}) du document « {version.Document.Reference} ».",
                    version.DocumentId);
            }

            return (null, version);
        }

        private async Task<CreateDocumentViewModel> ConstruireViewModelAvecListes(CreateDocumentViewModel vm)
        {
            vm.DirectionsDisponibles = await _context.Directions.ToListAsync();
            var subject = await _currentUser.GetSubjectAsync();

            // Human resources (without another publishing role) are offered only the types they manage.
            bool humanResourcesOnly = subject is { IsHumanResources: true, IsAdmin: false, IsEditor: false };
            vm.TypesDisponibles = humanResourcesOnly
                ? await _context.TypesDocument.Where(t => t.ManagedByHumanResources).ToListAsync()
                : await _context.TypesDocument.ToListAsync();

            // The direction is chosen by whoever publishes; an editor's own direction is only the starting choice of the form.
            if (subject is { IsAdmin: false, DirectionId: not null } && !humanResourcesOnly && vm.DirectionId == Guid.Empty)
                vm.DirectionId = subject.DirectionId.Value;

            await VerrouillerTypeSiEspaceAsync(vm);

            vm.CategoriesDisponibles = vm.TypeDocumentId != Guid.Empty
                ? await _context.Categories
                    .Where(c => c.TypeDocumentId == vm.TypeDocumentId)
                    .OrderBy(c => c.Nom)
                    .ToListAsync()
                : new List<Categorie>();

            vm.TitreFormulaire = TitreFormulaire;
            return vm;
        }

        private async Task VerrouillerTypeSiEspaceAsync(CreateDocumentViewModel vm)
        {
            if (!EstEspaceSpecialise) return;

            vm.TypeVerrouille = true;
            vm.TypeNomAffiche = TypeImposeNom;
            vm.TitreFormulaire = TitreFormulaire;

            var type = await _context.TypesDocument.FirstOrDefaultAsync(t => t.Id == TypeImposeId);
            if (type == null)
            {
                ModelState.AddModelError(string.Empty,
                    $"Le type « {TypeImposeNom} » est introuvable. Créez-le dans Types de documents.");
                return;
            }

            vm.TypeDocumentId = type.Id;
        }

        private void AppliquerLibellesListe(RechercheDocumentViewModel filtres)
        {
            filtres.TitrePage = TitreListe;
            filtres.LibelleBoutonCreation = LibelleBoutonCreation;
            filtres.LibelleAucunResultat = LibelleAucunResultat;
            filtres.LibelleBoutonImportation = LibelleBoutonImportation;
            filtres.EspaceSpecialise = EstEspaceSpecialise;
        }

        private bool AppartientAEspace(Document document)
        {
            if (!EstEspaceSpecialise) return true;
            return document.TypeDocumentId == TypeImposeId;
        }

        // Déplace toutes les versions d'un document vers un espace de stockage.
        // Renvoie null si tout s'est bien passé, sinon le message d'erreur à afficher.
        // Les chemins déjà déplacés sont laissés en l'état : ils restent valides puisque
        // c'est la valeur renvoyée par le stockage qui est enregistrée, et l'appelant
        // n'enregistre pas le changement de statut en cas d'échec.
        private async Task<string?> DeplacerVersionsAsync(Document document, string espaceCible)
        {
            // One transaction PER document (a mass archive handles each document on its own).
            var tx = _moveTx = ActivatorUtilities.CreateInstance<FileTransaction>(HttpContext.RequestServices);
            var originals = document.Versions.ToDictionary(v => v, v => v.CheminFichier);
            string? failure = await MoveVersionsAsync(document, espaceCible, tx);
            if (failure != null)
            {
                // All or nothing: what was already moved goes back, and the paths in memory are restored.
                await tx.RollbackAsync();
                foreach (var (version, path) in originals) version.CheminFichier = path;
            }

            return failure;
        }

        private FileTransaction? _moveTx;

        private static async Task<string> ComputeSha256Async(IFormFile file)
        {
            await using var stream = file.OpenReadStream();
            return Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream));
        }

        private IReadAuditRecorder ReadAuditRecorder => HttpContext.RequestServices.GetRequiredService<IReadAuditRecorder>();

        private IUploadGate UploadGate => HttpContext.RequestServices.GetRequiredService<IUploadGate>();

        // Only AFTER the change itself is saved: a failure leaves the requests intact (the per-call checks already make
        // their copies unreadable meanwhile).
        private Task<int> CloseRequestsAfterAsync(Guid documentId, string reason) =>
            HttpContext.RequestServices.GetRequiredService<IAccessRequestLifecycle>().CloseForDocumentAsync(documentId, reason);

        // The database refused the change after the files had moved: they go back.
        private async Task SaveOrUndoMovesAsync()
        {
            try
            {
                await _context.SaveChangesAsync();
                _moveTx?.Commit();
            }
            catch
            {
                if (_moveTx != null) await _moveTx.RollbackAsync();
                throw;
            }
        }

        private async Task<string?> MoveVersionsAsync(Document document, string espaceCible, FileTransaction tx)
        {
            foreach (var version in document.Versions)
            {
                try
                {
                    // In the archive space a file is named after its document ("REF - Title (v2).pdf"); elsewhere it keeps its name.
                    string? readableName = espaceCible == EspaceStockage.Archives ? ArchiveNaming.DocumentFileName(document, version) : null;
                    version.CheminFichier = await tx.MoveAsync(version.CheminFichier, espaceCible, document.Id.ToString(), readableName);
                }
                catch (FileNotFoundException)
                {
                    return $"le fichier de la version v{version.NumeroVersion} est introuvable dans le stockage "
                         + "(incohérence entre la base et le serveur de fichiers).";
                }
                catch (IOException ex)
                {
                    Logger.LogError(ex, "Moving version {Version} of document {DocumentId} failed.", version.NumeroVersion, document.Id);
                    return $"le fichier de la version v{version.NumeroVersion} n'a pas pu être déplacé "
                         + "(fichier verrouillé ou stockage indisponible).";
                }
                catch (UnauthorizedAccessException)
                {
                    return $"droits insuffisants sur le stockage pour déplacer la version v{version.NumeroVersion}.";
                }
            }

            return null;
        }

        // The only copy of "who is the current employee": delegates to ICurrentUser (read without tracking).
        private Task<Employe?> RecupererEmployeCourantAsync() => _currentUser.GetEmployeAsync();

        // The document exists but the subject may not see it: the answer is 404 (never "forbidden", which would
        // confirm that it exists), and the attempt is recorded as an anomaly (throttled).
        private async Task<IActionResult> HiddenDocumentAsync(Document document, string what)
        {
            await JournaliserAnomalieAsync(TypeAnomalie.AccesNonAutorise,
                $"Tentative d'accès non autorisé à {what} « {document.Reference} ».", document.Id);
            return NotFound();
        }

        // Write gate shared by every action that changes an existing document. Roles come from the DATABASE
        // (the [Authorize(Roles)] attribute is only a first filter, its lag bounded by the cookie validation):
        //  - neither administrator nor editor: 403 (a role failure), recorded as an anomaly;
        //  - not visible to the subject: 404 (and recorded), exactly as for a read;
        //  - visible but not editable (blocked, or an editor of another direction, Q1): 404 for the editor,
        //    an explanatory message for the administrator facing a blocked document.
        // Returns null when the subject may change the document.
        // Archiving and reactivating: the editing guard first (role, visibility, blocked), then the narrower archiving scope. A human-resources
        // account that is also an editor of ANOTHER direction can edit the managed types everywhere but archives its own direction only.
        private async Task<IActionResult?> GuardArchiveAsync(Document document, string what)
        {
            var refus = await GuardEditAsync(document, what);
            if (refus != null) return refus;

            var subject = await _currentUser.GetSubjectAsync();
            if (subject != null && await _access.CanArchiveAsync(subject, document.Id)) return null;

            await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                $"Tentative de {what} du document « {document.Reference} » hors du périmètre d'archivage.", document.Id);
            return NotFound();
        }

        private async Task<IActionResult?> GuardEditAsync(Document document, string what)
        {
            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            if (!subject.IsAdmin && !subject.IsEditor && !subject.IsHumanResources)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                    $"Tentative de modification ({what}) du document « {document.Reference} » sans rôle d'édition.", document.Id);
                return Forbid();
            }

            if (await _access.CanEditAsync(subject, document.Id)) return null;

            if (await _access.EvaluateAsync(subject, document.Id) == DocumentAccess.NotFound)
                return await HiddenDocumentAsync(document, what);

            if (document.EstBloque)
            {
                TempData["Erreur"] = "Ce document est bloqué : débloquez-le avant de le modifier.";
                return RedirectToAction(nameof(Details), new { id = document.Id });
            }

            // An editor of another direction (Q1).
            await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                $"Tentative de modification ({what}) du document « {document.Reference} » d'une autre direction.", document.Id);
            return NotFound();
        }

        // ---- E-mail announcement of a published version: one page for every type (notes, procédures, any space) ----

        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> Annoncer(Guid id, [FromServices] IPublicationAnnouncementService announcements)
        {
            var (refus, document) = await LoadForAnnouncementAsync(id);
            if (refus != null) return refus;

            var draft = await announcements.DraftAsync(document!.Id);
            if (draft == null) return NotFound();

            var vm = new PublicationAnnouncementViewModel { DocumentId = document.Id, Subject = draft.Subject, Body = draft.Body };
            FillAnnouncement(vm, draft);
            return VueDocuments("Annoncer", vm);
        }

        // Queues the message for the typed addresses (once per version).
        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> Annoncer(PublicationAnnouncementViewModel vm,
            [FromServices] IPublicationAnnouncementService announcements, [FromServices] IArchiveZipService archives)
        {
            var (refus, document) = await LoadForAnnouncementAsync(vm.DocumentId);
            if (refus != null) return refus;

            var draft = await announcements.DraftAsync(document!.Id);
            if (draft == null) return NotFound();

            // A form sent from the fiche is shown again on the fiche; one sent from the page reached after a publication, on that page.
            async Task<IActionResult> ShowFormAgainAsync()
            {
                FillAnnouncement(vm, draft);
                return vm.FromDetails
                    ? await RenderDetailsAsync(document!.Id, archives, announcements, vm, recordConsultation: false)
                    : VueDocuments("Annoncer", vm);
            }

            if (!ModelState.IsValid) return await ShowFormAgainAsync();

            var author = await RecupererEmployeCourantAsync();
            if (author == null) return Forbid();

            var outcome = await announcements.SendAsync(document.Id, vm.Subject, vm.Body, vm.Recipients, author);
            switch (outcome.Kind)
            {
                case AnnouncementOutcomeKind.Sent:
                    await _audit.JournaliserAsync(author, TypeActionAudit.PublicationAnnounced, document.Reference,
                        $"Notification de la version {draft.VersionNumber} envoyée à {outcome.RecipientCount} destinataire(s)"
                        + (outcome.ExternalCount > 0 ? $", dont {outcome.ExternalCount} hors des domaines de la banque." : "."), documentId: document.Id);
                    TempData["Message"] = $"Notification envoyée à {outcome.RecipientCount} destinataire(s) (mise en file d'envoi)."
                        + (outcome.WithoutAccessCount > 0
                            ? $" Attention : {outcome.WithoutAccessCount} adresse(s) ne correspondent à aucun compte autorisé à voir ce document ; "
                              + "ces personnes recevront le message mais ne pourront pas l'ouvrir."
                            : string.Empty);
                    return RedirectToAction(nameof(Details), new { id = document.Id });

                case AnnouncementOutcomeKind.AlreadyAnnounced:
                    TempData["Erreur"] = "Cette version a déjà été notifiée : aucun e-mail n'a été renvoyé.";
                    return RedirectToAction(nameof(Details), new { id = document.Id });

                case AnnouncementOutcomeKind.NotAnnounceable:
                    TempData["Erreur"] = outcome.Message ?? "Ce document ne peut pas être notifié.";
                    return RedirectToAction(nameof(Details), new { id = document.Id });

                default: // an invalid or missing address, an empty text, the daily ceiling
                    ModelState.AddModelError(string.Empty, outcome.Message ?? "La notification n'a pas pu être envoyée.");
                    return await ShowFormAgainAsync();
            }
        }

        // The document is checked like any change: it belongs to this space and the subject may edit it (the editor of its
        // direction, human resources for the types they manage, an administrator).
        private async Task<(IActionResult? Refus, Document? Document)> LoadForAnnouncementAsync(Guid id)
        {
            var document = await _context.Documents.Include(d => d.TypeDocument).FirstOrDefaultAsync(d => d.Id == id);
            if (document == null || !AppartientAEspace(document)) return (NotFound(), null);

            var refus = await GuardEditAsync(document, "notification de la publication par mail");
            return (refus, refus == null ? document : null);
        }

        private static void FillAnnouncement(PublicationAnnouncementViewModel vm, AnnouncementDraft draft)
        {
            vm.Reference = draft.Reference;
            vm.Title = draft.Title;
            vm.TypeName = draft.TypeName;
            vm.VersionNumber = draft.VersionNumber;
            vm.Refusal = draft.Refusal;

            if (draft.Existing is { } existing)
            {
                vm.AlreadySentAt = existing.SentAt;
                vm.AlreadySentCount = existing.RecipientCount;
                vm.AlreadySentBy = $"{existing.SentByEmploye.Prenom} {existing.SentByEmploye.Nom}";
            }
        }

        // ---- History of the notifications by e-mail sent for publications (three-dots menu of the document lists) ----

        private const int AnnouncementHistoryPageSize = 20;

        // The same people who may announce read the history, each within their own scope (IDocumentAccessPolicy); in a dedicated
        // space only that type is listed, on the general list every type.
        [Authorize(Roles = RoleNames.Editeur + "," + RoleNames.AdministrateurIT + "," + RoleNames.HumanResources)]
        public async Task<IActionResult> HistoriqueMails(int page = 1)
        {
            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            var query = _access.FilterAnnouncementHistory(subject, _context.PublicationAnnouncements.AsNoTracking());
            if (TypeImposeId is { } typeId) query = query.Where(a => a.Document.TypeDocumentId == typeId);

            int total = await query.CountAsync();
            int pageCount = Math.Max(1, (int)Math.Ceiling(total / (double)AnnouncementHistoryPageSize));
            page = Math.Clamp(page, 1, pageCount);

            var rows = await query
                .OrderByDescending(a => a.SentAt)
                .Skip((page - 1) * AnnouncementHistoryPageSize).Take(AnnouncementHistoryPageSize)
                .Select(a => new
                {
                    a.DocumentId, a.Document.Reference, a.Document.Titre, TypeName = a.Document.TypeDocument.Nom,
                    a.VersionDocument.NumeroVersion, a.SentAt, a.SentByEmploye.Prenom, a.SentByEmploye.Nom,
                    a.RecipientCount, a.Subject, a.Body, a.Recipients,
                    // How far the delivery went (the messages of the announcement in the queue; none for the oldest announcements).
                    Sent = _context.CourrielsSortants.Count(c => c.PublicationAnnouncementId == a.Id && c.Statut == StatutCourriel.Envoye),
                    Failed = _context.CourrielsSortants.Count(c => c.PublicationAnnouncementId == a.Id && c.Statut == StatutCourriel.Echec),
                    Pending = _context.CourrielsSortants.Count(c => c.PublicationAnnouncementId == a.Id
                                                                    && (c.Statut == StatutCourriel.EnAttente || c.Statut == StatutCourriel.EnCours))
                })
                .ToListAsync();

            var vm = new AnnouncementHistoryViewModel
            {
                TitrePage = $"Historique des notifications — {TitreListe}",
                ShowType = !EstEspaceSpecialise,
                Total = total, Page = page, PageCount = pageCount,
                Rows = rows.Select(r => new AnnouncementHistoryRow(
                    r.DocumentId, r.Reference, r.Titre, r.TypeName, r.NumeroVersion, r.SentAt, $"{r.Prenom} {r.Nom}",
                    r.RecipientCount, r.Subject, r.Body,
                    r.Recipients.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    r.Sent, r.Pending, r.Failed)).ToList()
            };
            ViewData["BackController"] = ControllerContext.ActionDescriptor.ControllerName;
            ViewData["BackAction"] = nameof(Index);
            ViewData["BackLabel"] = TitreListe;
            return VueDocuments("HistoriqueMails", vm);
        }

        // Import: administrators, editors (in every dedicated space), or human resources on a type they manage. Decided from the DATABASE
        // role and type (the [Authorize] attribute is only a first filter); refused with an anomaly otherwise.
        // Administrators import from the whole import root. Editors and human resources import from the folder of the space only (named
        // like its slug, for example "notes-de-service"): the same root serves every type, and the other folders are not theirs.
        private async Task<IActionResult?> ImportForbiddenAsync(IImportDocumentsService? import = null)
        {
            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();
            import?.ActAs(subject);
            if (subject.IsAdmin) return null;

            if (subject.IsEditor && subject.MayAccessDocuments)
            {
                import?.ConfineTo(TypeImposeSlug);
                return null;
            }

            if (subject.IsHumanResources && subject.MayAccessDocuments
                && await _context.TypesDocument.AnyAsync(t => t.Id == TypeImposeId && t.ManagedByHumanResources))
            {
                import?.ConfineTo(TypeImposeSlug);
                return null;
            }

            await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                $"Tentative d'importation dans « {TypeImposeNom} » sans droit d'importation sur ce type.");
            return Forbid();
        }

        // Block and unblock: administrators only, decided from the database role.
        private async Task<IActionResult?> GuardAdminAsync(Document document, string what)
        {
            var subject = await _currentUser.GetSubjectAsync();
            if (subject == null) return Challenge();

            if (!subject.IsAdmin)
            {
                await JournaliserAnomalieAsync(TypeAnomalie.TentativeModification,
                    $"Tentative de {what} du document « {document.Reference} » sans rôle d'administrateur.", document.Id);
                return Forbid();
            }

            return await _access.EvaluateAsync(subject, document.Id) == DocumentAccess.NotFound
                ? await HiddenDocumentAsync(document, what)
                : null;
        }

        // Visible but archived (Q6, Q7): never the document or its original versions. Only a request that is
        // accepted and still inside its availability period opens the EXTRACTED COPY, through the *CopieDemande actions.
        private async Task<IActionResult> ArchiveAccessRequiredAsync(AccessSubject subject, Document document)
        {
            if (subject.EmployeId == null) return Forbid();

            var demandes = await _context.DemandesAcces.AsNoTracking()
                .Where(da => da.DocumentId == document.Id && da.DemandeurId == subject.EmployeId)
                .OrderByDescending(da => da.DateDemande)
                .ToListAsync();

            DateTime maintenant = _time.GetLocalNow().DateTime;
            var valid = demandes.FirstOrDefault(da => da.AccesTemporaireValide(maintenant));
            var derniere = demandes.FirstOrDefault();

            ViewData["PeutTelecharger"] = _access.MayDownload(subject);
            return VueDocuments("AccesArchiveRequis", new AccesArchiveViewModel
            {
                DocumentId = document.Id,
                Reference = document.Reference,
                Titre = document.Titre,
                CopieDemandeId = valid?.Id,
                DateExpirationAcces = valid?.DateExpirationAcces,
                DemandeExistante = derniere == null ? null : new DemandeAccesResumeViewModel
                {
                    Statut = derniere.Statut,
                    DateDemande = derniere.DateDemande,
                    Motif = derniere.Motif
                }
            });
        }



        // Extensions autorisées à l'upload (PDF, Word, Excel, images, audio, vidéo), alignées sur ObtenirTypeMime.
        private static bool EstExtensionAutorisee(string nomFichier) => ged_banque.Security.AllowedFileTypes.IsAllowed(nomFichier);

        // Enregistre une anomalie dans le journal 

        private Task JournaliserAnomalieAsync(TypeAnomalie type, string description, Guid? documentId = null)
            => HttpContext.RequestServices.GetRequiredService<IAnomalyRecorder>().RecordAsync(type, description, documentId);
    }
}