namespace ged_banque.ViewModels
{
    // Données agrégées pour le tableau de bord de supervision du stockage documentaire (AdministrateurIT).
    public class SupervisionViewModel
    {
        
        public string CheminRacineMesure { get; set; } = string.Empty;

        // --- Espace de stockage documentaire
        public long CapaciteTotaleOctets { get; set; }
        public long EspaceUtiliseOctets { get; set; }

        /// <summary>Date de la dernière mesure nocturne du partage (null : pas encore mesuré).</summary>
        public DateTime? DateMesureStockage { get; set; }
        public long EspaceLibreOctets { get; set; }
        public double PourcentageUtilisation { get; set; }

        // --- Seuils d'alerte 
        public double SeuilAvertissementPourcent { get; set; }
        public double SeuilCritiquePourcent { get; set; }
        public string NiveauAlerte { get; set; } = "Normal"; 

        // The periodic antivirus self-test failed: uploads are refused until it passes again.
        public bool AntivirusInactif { get; set; }

        // The application's database account may rewrite the audit tables (scripts/sql-least-privilege.sql not applied).
        public bool JournalAuditReecrivable { get; set; }

        //  Compteurs généraux 
        public int NombreFichiers { get; set; }
        public int NombreDocuments { get; set; }
        public int NombreVersions { get; set; }

        /// <summary>One card per document type of the database (an administrator's new type has its own at once), with its documents.</summary>
        public List<CompteurTypeDocument> DocumentsParType { get; set; } = new();

        public List<StockageParDirection> RepartitionParDirection { get; set; } = new();

        // --- Évolution du stockage dans le temps (taille cumulée, jour par jour) ---
        public List<PointEvolutionStockage> EvolutionStockage { get; set; } = new();

        // Formatage lisible d'une taille en octets (o / Ko / Mo / Go / To).
        public static string FormaterTaille(long octets)
        {
            string[] unites = { "o", "Ko", "Mo", "Go", "To" };
            double taille = octets;
            int i = 0;
            while (taille >= 1024 && i < unites.Length - 1)
            {
                taille /= 1024;
                i++;
            }
            return $"{taille:0.##} {unites[i]}";
        }
    }

    public class StockageParDirection
    {
        public string Direction { get; set; } = string.Empty;
        public int NombreDocuments { get; set; }
        public long TailleOctets { get; set; }
    }

    public class PointEvolutionStockage
    {
        public DateTime Date { get; set; }
        public long TailleCumuleeOctets { get; set; }
    }

    /// <summary>The number of documents of one type; <see cref="Slug"/> is set when the type has its own space (the card then links to it).</summary>
    public record CompteurTypeDocument(string Nom, string? Slug, int NombreDocuments);
}
