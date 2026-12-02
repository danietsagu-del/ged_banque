using System.ComponentModel.DataAnnotations;
using ged_banque.Services;

namespace ged_banque.ViewModels
{
    /// <summary>The page where the publisher types the addresses and the text of the e-mail announcing a published version.</summary>
    public class PublicationAnnouncementViewModel
    {
        public Guid DocumentId { get; set; }

        [Required(ErrorMessage = "L'objet est obligatoire.")]
        [StringLength(PublicationAnnouncementService.SubjectMaxLength, ErrorMessage = "L'objet ne peut pas dépasser 200 caractères.")]
        [Display(Name = "Objet de l'e-mail")]
        public string Subject { get; set; } = string.Empty;

        [Required(ErrorMessage = "Le message est obligatoire.")]
        [StringLength(PublicationAnnouncementService.BodyMaxLength, ErrorMessage = "Le message ne peut pas dépasser 5 000 caractères.")]
        [Display(Name = "Message")]
        public string Body { get; set; } = string.Empty;

        [Required(ErrorMessage = "Indiquez au moins une adresse e-mail.")]
        [StringLength(PublicationAnnouncementService.BodyMaxLength, ErrorMessage = "La liste des adresses est trop longue.")]
        [Display(Name = "Adresses e-mail des destinataires")]
        public string Recipients { get; set; } = string.Empty;

        /// <summary>The form was sent from the document sheet (an error then shows the sheet again, not the dedicated page).</summary>
        public bool FromDetails { get; set; }

        // --- Display only (rebuilt by the server, never trusted from the form) ---
        public string Reference { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string TypeName { get; set; } = string.Empty;
        public int VersionNumber { get; set; }
        public string? Refusal { get; set; }
        public DateTime? AlreadySentAt { get; set; }
        public int AlreadySentCount { get; set; }
        public string? AlreadySentBy { get; set; }
    }
}
