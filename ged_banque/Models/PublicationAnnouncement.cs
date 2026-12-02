namespace ged_banque.Models
{
    /// <summary>
    /// The e-mail announcement of a published version: who sent it, what it said, to how many people. One announcement per
    /// version at most (unique index on <see cref="VersionDocumentId"/>): a second click, a second tab or a second
    /// publisher cannot send the same announcement twice. The e-mails themselves go through the outgoing queue.
    /// </summary>
    public class PublicationAnnouncement : BaseEntity
    {
        public Guid DocumentId { get; set; }
        public Document Document { get; set; } = null!;

        public Guid VersionDocumentId { get; set; }
        public VersionDocument VersionDocument { get; set; } = null!;

        public Guid SentByEmployeId { get; set; }
        public Employe SentByEmploye { get; set; } = null!;

        public DateTime SentAt { get; set; }

        public string Subject { get; set; } = string.Empty;

        public string Body { get; set; } = string.Empty;

        public int RecipientCount { get; set; }

        /// <summary>The addresses the announcement was sent to, separated by semicolons (empty for the rows written before they were kept).</summary>
        public string Recipients { get; set; } = string.Empty;
    }
}
