namespace ged_banque.Services;

/// <summary>The content checks of an import file at the analysis (the first bytes, the Office container).</summary>
public static class ImportContentCheck
{
    /// <summary>
    /// Null when the content is acceptable OR cannot be read now (a file held by another program): the analysis does not fail on
    /// it, and the import checks the stored copy through the upload gate anyway. Otherwise the French reason for the line.
    /// </summary>
    public static async Task<string?> RefusalAsync(string physicalPath, CancellationToken cancellationToken)
    {
        string? refusal;
        try
        {
            refusal = await ged_banque.Security.FileContentCheck.CheckAsync(
                physicalPath, new FileInfo(physicalPath).Length, () => File.OpenRead(physicalPath), cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        return refusal is null ? null : "Fichier refusé : " + refusal;
    }
}
