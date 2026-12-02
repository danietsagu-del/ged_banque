using ged_banque.Models.Enums;

namespace ged_banque.ViewModels
{
    public class AuditLogFiltresViewModel
    {
        public TypeActionAudit? TypeAction { get; set; }
        public ResultatAudit? Resultat { get; set; }
        public string? Acteur { get; set; }
        public string? Cible { get; set; }
        public DateTime? DateDebut { get; set; }
        public DateTime? DateFin { get; set; }
    }

    public class AuditLogItemViewModel
    {
        public DateTime DateHeure { get; set; }
        public string Acteur { get; set; } = string.Empty;
        public TypeActionAudit TypeAction { get; set; }
        public string Cible { get; set; } = string.Empty;
        public Guid? DocumentId { get; set; }
        public string Details { get; set; } = string.Empty;
        public ResultatAudit Resultat { get; set; }
    }
}
