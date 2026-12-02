namespace ged_banque.Models
{
   
    // Fiche d'indexation d'un document. Les fichiers physiques et leur historique
    
    public class Document : BaseEntity
    {
        public string Reference { get; set; } = string.Empty; // unique

        public string Titre { get; set; } = string.Empty;

        public DateTime DatePublication { get; set; }

        public bool EstActif { get; set; } = true;

        // Statut du DOCUMENT 
       
        public Enums.StatutDocument Statut { get; set; } = Enums.StatutDocument.EnCours;

        public DateTime? DateArchivage { get; set; } // renseignée uniquement quand Statut = Archive

        /// <summary>How the archiving happened (set by each flow).</summary>
        public Enums.ArchivedVia ArchivedVia { get; set; }

        /// <summary>Optimistic concurrency token: two simultaneous changes of the same document cannot both win.</summary>
        public byte[] RowVersion { get; set; } = [];

        /// <summary>Touched by every publication of a version: it makes the concurrency token really checked.</summary>
        public DateTime? LastPublishedAt { get; set; }


        // Sprint 4 : blocage d'un document suspect par l'AdministrateurIT.
        // Un document bloqué est invisible et non consultable/téléchargeable pour les non-admins.
        public bool EstBloque { get; set; } = false;

        // Document issu d'une importation historique : sa référence d'origine est conservée
        // et il ne doit pas faire évoluer le compteur de génération automatique.
        public bool EstImporte { get; set; } = false;

        //  L'Employé (Éditeur) qui a créé et publié le document 
        public Guid EmployeId { get; set; }
        public Employe Employe { get; set; } = null!;

        public Guid DirectionId { get; set; }
        public Direction Direction { get; set; } = null!;

        public Guid CategorieId { get; set; }
        public Categorie Categorie { get; set; } = null!;

        public Guid TypeDocumentId { get; set; }
        public TypeDocument TypeDocument { get; set; } = null!;

        //  Visibilité et contrôle d'accès 
        // true  -> tout employé authentifié peut consulter le document
        // false -> seuls les employés rattachés à une des DirectionsAutorisees y ont accès
        public bool VisibleParTous { get; set; } = true;

        public ICollection<Direction> DirectionsAutorisees { get; set; } = new List<Direction>();


        public ICollection<VersionDocument> Versions { get; set; } = new List<VersionDocument>();
        public ICollection<AnomalieLog> Anomalies { get; set; } = new List<AnomalieLog>();
    }
}

