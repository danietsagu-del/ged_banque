namespace ged_banque.ViewModels
{
    /// <summary>The history of the e-mails sent to announce publications (one page of it).</summary>
    public class AnnouncementHistoryViewModel
    {
        public string TitrePage { get; set; } = string.Empty;

        /// <summary>Show the document type column (the general list mixes every type; a dedicated space shows one).</summary>
        public bool ShowType { get; set; }

        public IReadOnlyList<AnnouncementHistoryRow> Rows { get; set; } = [];
        public int Total { get; set; }
        public int Page { get; set; } = 1;
        public int PageCount { get; set; } = 1;
    }

    /// <param name="Recipients">The addresses kept with the notification; empty for the rows written before they were kept.</param>
    /// <param name="Sent">E-mails of the notification already sent, <paramref name="Pending"/> still waiting, <paramref name="Failed"/> failed for good
    /// (all zero for the oldest rows, written before the e-mails were tied to their notification).</param>
    public sealed record AnnouncementHistoryRow(
        Guid DocumentId, string Reference, string Title, string TypeName, int VersionNumber, DateTime SentAt, string SentBy,
        int RecipientCount, string Subject, string Body, IReadOnlyList<string> Recipients, int Sent, int Pending, int Failed);
}
