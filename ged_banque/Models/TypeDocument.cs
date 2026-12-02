namespace ged_banque.Models
{
    // Nature/type du document (ex: Contrat, Procédure, Note de service) différent du format de fichier.
   
    public class TypeDocument : BaseEntity
    {
        public string Nom { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        // Préfixe configurable (ex. NSE, PRO) utilisé pour générer Document.Reference.
        public string CodeReference { get; set; } = string.Empty;

        // Dernier numéro séquentiel attribué pour ce type (NSE-0001 => 1).
        public int DernierNumero { get; set; }

        // --- Espace dédié -----------------------------------------------------------
        // Un type marqué « espace dédié » obtient automatiquement sa page complète
        // (liste filtrée, publication, importation, archivage en masse, impression,
        // export) et son entrée dans le menu, sans aucune modification de code.

        public bool EstEspaceDedie { get; set; } = true;

        // Segment d'URL de l'espace : /espace/{Slug}. Dérivé du nom, unique.
        public string Slug { get; set; } = string.Empty;

        // Libellés d'affichage. Vides = déduits du nom (le français ne permet pas de
        // deviner le genre : « Nouvelle procédure » mais « Nouveau contrat »).
        public string? LibellePluriel { get; set; }
        public string? LibelleCreation { get; set; }

        // Icône Bootstrap Icons affichée dans le menu (ex. bi-journal-text).
        public string? Icone { get; set; }

        // The human-resources role (RoleNames.HumanResources) imports, publishes and versions the documents of this type,
        // for every direction. Set by an administrator; the migration sets it for the notes de service (NSE) and procédures (PRO).
        public bool ManagedByHumanResources { get; set; }

        public ICollection<Document> Documents { get; set; } = new List<Document>();

        public ICollection<Categorie> Categories { get; set; } = new List<Categorie>();
    }
}