using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Controllers
{
    // Espace dédié d'un type de document, résolu à partir de l'URL : /espace/{slug}.
    // Un seul contrôleur dessert TOUS les types marqués « espace dédié », y compris ceux
    // créés après la mise en production : il n'y a plus de classe à écrire par type.
    // Il hérite de DocumentsController et se contente de renseigner le type imposé et les
    // libellés — toutes les fonctionnalités (publication, importation, archivage en masse,
    // impression, export, sélection) proviennent donc du même code que les espaces
    // historiques, avec les mêmes contrôles d'autorisation.
    [Route("espace/{slug}/{action=Index}/{id?}")]
    public class EspaceController : DocumentsController
    {
        private readonly ApplicationDbContext _contexte;
        private TypeDocument? _type;

        private readonly TimeProvider _time;

        public EspaceController(
            ApplicationDbContext context,
            UserManager<ApplicationUser> userManager,
            IStockageFichiers stockage,
            IGenerateurReferenceDocument generateurReference,
            IAuditService audit, TimeProvider time,
            ICurrentUser currentUser, IDocumentAccessPolicy access)
            : base(context, userManager, stockage, generateurReference, audit, time, currentUser, access)
        {
            _time = time;
            _contexte = context;
        }

        // Le type est chargé une fois par requête, avant l'action : les propriétés
        // ci-dessous restent de simples accesseurs, sans appel à la base.
        public override async Task OnActionExecutionAsync(
            ActionExecutingContext context, ActionExecutionDelegate next)
        {
            string slug = (RouteData.Values["slug"] as string ?? string.Empty).Trim().ToLowerInvariant();

            _type = await _contexte.TypesDocument
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Slug == slug && t.EstEspaceDedie);

            // Slug inconnu, ou espace désactivé : la page n'existe pas.
            if (_type == null)
            {
                context.Result = NotFound();
                return;
            }

            await next();
        }

        protected override string? TypeImposeNom => _type?.Nom;

        protected override Guid? TypeImposeId => _type?.Id;

        protected override string? TypeImposeSlug => _type?.Slug;

        protected override string TitreListe =>
            !string.IsNullOrWhiteSpace(_type?.LibellePluriel) ? _type!.LibellePluriel! : (_type?.Nom ?? "Documents");

        protected override string LibelleBoutonCreation =>
            !string.IsNullOrWhiteSpace(_type?.LibelleCreation)
                ? _type!.LibelleCreation!
                : $"+ Nouveau document : {_type?.Nom}";

        protected override string TitreFormulaire => LibelleBoutonCreation.TrimStart('+', ' ');

        protected override string MessageSuccesPublication => $"{_type?.Nom} publié(e) avec succès.";

        protected override string LibelleAucunResultat =>
            $"Aucun document de type « {_type?.Nom} » ne correspond à ces critères.";

        protected override string LibelleBoutonImportation => $"Importer des documents : {TitreListe}";

        protected override string TitrePageImportation => $"Importer — {TitreListe}";

        protected override string LibelleConfirmerImportation => "Importer les lignes valides";
    }
}
