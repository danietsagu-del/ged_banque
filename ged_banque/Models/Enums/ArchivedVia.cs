namespace ged_banque.Models.Enums
{
    /// <summary>How a document came to be archived: only <see cref="Mass"/> must have an entry in an archive ZIP.</summary>
    public enum ArchivedVia
    {
        None = 0,
        Single = 1,
        Mass = 2,
        Import = 3
    }
}
