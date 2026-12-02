namespace ged_banque.Services;

/// <summary>
/// What the person who imports may decide through the import file. Without a subject (<see cref="IImportDocumentsService.ActAs"/>
/// never called), the import is closed: no archived document, and the author column is never applied.
/// </summary>
public static class ImportRules
{
    public const string AuthorIgnored = "Auteur ignoré : vous serez l'auteur du document importé.";

    /// <summary>The author named in the file is applied for an administrator only (taking over the history of the bank).</summary>
    public static bool AppliesAuthor(AccessSubject? importer) => importer is { IsAdmin: true, MayAccessDocuments: true };

    /// <summary>Null when the importer may create an archived document in this direction, otherwise the French reason.</summary>
    public static string? ArchiveRefusal(IDocumentAccessPolicy policy, AccessSubject? importer, Guid directionId)
    {
        if (importer != null && policy.MayCreateArchivedIn(importer, directionId)) return null;
        return importer is { IsEditor: true }
            ? "Statut Archivé non autorisé : vous ne pouvez archiver que les documents de votre direction."
            : "Statut Archivé non autorisé : vous ne pouvez pas archiver de document.";
    }
}

/// <summary>The upload gate refused the file of an import line (content, Office container or antivirus): the line fails, the others go on.</summary>
public sealed class ImportFileRefusedException(string reason) : Exception(reason);
