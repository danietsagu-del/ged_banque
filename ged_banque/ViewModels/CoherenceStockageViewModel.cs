using ged_banque.Services;

namespace ged_banque.ViewModels
{
    // Résultat du contrôle de cohérence base de données <-> stockage (page Supervision > Cohérence).
    // Sert de contrôle avant mise en production et après toute reprise de données, restauration de la base ou
    // changement de serveur de fichiers. L'inventaire est complet (sans limite) ; chaque liste est affichée par pages.
    public class CoherenceStockageViewModel
    {
        public string CheminRacine { get; set; } = string.Empty;

        /// <summary>Identifier of the inventory this visit built: the pager links carry it so the next pages reuse it.</summary>
        public Guid ReportId { get; set; }

        public int NombreVersions { get; set; }
        public int NombreFichiersStockage { get; set; }

        // Versions dont le fichier est absent, vide, de taille anormale ou à un autre emplacement que celui de la base.
        public PagedList<VersionIssue> Problemes { get; set; } = PagedList<VersionIssue>.Empty;

        // « Versions perdues » : fichiers d'un document existant que plus aucune version ne référence.
        public PagedList<LostVersion> VersionsPerdues { get; set; } = PagedList<LostVersion>.Empty;

        // Candidats à la quarantaine (jamais supprimés).
        public PagedList<OrphanCandidate> Orphelins { get; set; } = PagedList<OrphanCandidate>.Empty;

        // Autres fichiers sans référence : signalés seulement.
        public PagedList<string> AutresFichiers { get; set; } = PagedList<string>.Empty;

        public bool ToutEstCoherent =>
            Problemes.Total == 0 && VersionsPerdues.Total == 0 && Orphelins.Total == 0 && AutresFichiers.Total == 0;
    }

    public sealed class PagedList<T>
    {
        public const int PageSize = 50;

        public static PagedList<T> Empty { get; } = new([], 1, 0);

        public PagedList(IReadOnlyList<T> items, int page, int total)
        {
            Items = items;
            Page = page;
            Total = total;
        }

        public IReadOnlyList<T> Items { get; }
        public int Page { get; }
        public int Total { get; }
        public int PageCount => Math.Max(1, (Total + PageSize - 1) / PageSize);

        public static PagedList<T> Of(IReadOnlyList<T> all, int requestedPage)
        {
            int count = Math.Max(1, (all.Count + PageSize - 1) / PageSize);
            int page = Math.Clamp(requestedPage, 1, count);
            return new PagedList<T>(all.Skip((page - 1) * PageSize).Take(PageSize).ToList(), page, all.Count);
        }
    }

    /// <summary>Page links of one list of the coherence page: the other lists keep their current page.</summary>
    public sealed class PagerViewModel(string parameter, int page, int pageCount, CoherenceStockageViewModel all)
    {
        public string Parameter => parameter;
        public int Page { get; } = page;
        public int PageCount { get; } = pageCount;

        public Dictionary<string, string> Route(int target) => new()
        {
            ["r"] = all.ReportId.ToString(),
            ["pp"] = (parameter == "pp" ? target : all.Problemes.Page).ToString(),
            ["pl"] = (parameter == "pl" ? target : all.VersionsPerdues.Page).ToString(),
            ["po"] = (parameter == "po" ? target : all.Orphelins.Page).ToString(),
            ["pa"] = (parameter == "pa" ? target : all.AutresFichiers.Page).ToString()
        };
    }
}
