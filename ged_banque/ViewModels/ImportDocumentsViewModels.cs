using ged_banque.Models.Enums;

namespace ged_banque.ViewModels
{
    public class ImportDocumentsViewModel
    {
        public string TypeNom { get; set; } = string.Empty;

        public string TitrePage { get; set; } = "Importer des documents";

        public string LibelleConfirmer { get; set; } = "Importer les lignes valides";

        public string CheminRacineFichiersHistoriques { get; set; } = string.Empty;

        // Identifiant du fichier source enregistré côté serveur (jamais un chemin).
        public Guid? IdentifiantImport { get; set; }

        public string? NomFichierSource { get; set; }

        public ResultatAnalyseImportViewModel? Analyse { get; set; }

        // --- Importation par parcours du serveur de fichiers ---------------------------
        // Vrai quand l'analyse affichée provient du parcours du répertoire (et non d'un CSV).
        public bool ModeDossier { get; set; }

        // Sous-dossier à explorer sous la racine configurée. Vide = toute la racine.
        public string? SousDossier { get; set; }

        public bool Recursif { get; set; } = true;

        // Valeurs retenues quand l'arborescence ne permet pas de les déduire.
        public string? DirectionParDefaut { get; set; }
        public string? CategorieParDefaut { get; set; }

        public List<Models.Direction> DirectionsDisponibles { get; set; } = new();
        public List<Models.Categorie> CategoriesDisponibles { get; set; } = new();
    }

    public class ResultatAnalyseImportViewModel
    {
        public int NombreLignes { get; set; }

        public int NombreValides { get; set; }

        public int NombreErreurs { get; set; }

        // Fichiers dont la référence existe déjà dans la GED : ignorés à l'importation.
        public int NombreDejaImportes { get; set; }

        // Renseigné en mode parcours : nombre de fichiers rencontrés dans l'arborescence.
        public int NombreFichiersParcourus { get; set; }

        // Message d'information sur le parcours (racine explorée, limite atteinte...).
        public string? MessageParcours { get; set; }

        public List<LigneImportViewModel> Lignes { get; set; } = new();
    }

    public class LigneImportViewModel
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

        /// <summary>"TOUS" (visible by everybody) or direction codes separated by "|". Empty = the document's own direction only.</summary>
        public string Visibilite { get; set; } = string.Empty;

        // Nom du fichier physique tel qu'il existe sur le serveur de fichiers.
        public string NomFichierOrigine { get; set; } = string.Empty;

        public StatutLigneImport StatutLigne { get; set; }

        public string Message { get; set; } = string.Empty;
    }

    public class ResultatExecutionImportViewModel
    {
        public int NombreImportes { get; set; }

        public int NombreEchecs { get; set; }

        /// <summary>Lines whose reference was imported meanwhile (a concurrent import): neither an import nor a failure.</summary>
        public int NombreDejaImportes { get; set; }

        public List<string> Messages { get; set; } = new();
    }
}
