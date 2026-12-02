namespace ged_banque.Models
{
    
    // Une version physique d'un Document. Lors de la publication d'une nouvelle
    
   
    public class VersionDocument : BaseEntity
    {
        public int NumeroVersion { get; set; }

        public DateTime DateDebutValidite { get; set; }

        public DateTime? DateFinValidite { get; set; } // null tant que la version est active

        public string CheminFichier { get; set; } = string.Empty; // chemin serveur

        public bool EstActive { get; set; } = true;

        /// <summary>SHA-256 of the stored file (lowercase hexadecimal), computed when the file is written.</summary>
        public string? Sha256 { get; set; }

        public long? SizeBytes { get; set; }

        public Guid DocumentId { get; set; }
        public Document Document { get; set; } = null!;
    }
}