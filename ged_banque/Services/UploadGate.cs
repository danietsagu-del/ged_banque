using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using ged_banque.Options;
using ged_banque.Security;
using Microsoft.Extensions.Options;

namespace ged_banque.Services;

/// <summary>The single check every upload goes through: size, type, CONTENT, then the antivirus.</summary>
public interface IUploadGate
{
    /// <summary>Null when the file may be stored, otherwise the French reason (and an anomaly is recorded when relevant).</summary>
    Task<string?> CheckAsync(IFormFile file, Guid? documentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The same check for a file that does not come from a form (a file imported from the file server). Each call of
    /// <paramref name="open"/> must give a fresh stream at position 0.
    /// </summary>
    Task<string?> CheckAsync(Func<Stream> open, long length, string fileName, Guid? documentId, CancellationToken cancellationToken = default);
}

public sealed class UploadGate(
    IAntivirusScanner scanner, ApplicationDbContext context, ICurrentUser currentUser, IFileCourriels mailQueue,
    IOptions<SecurityOptions> security, TimeProvider time, ILogger<UploadGate> logger) : IUploadGate
{
    public Task<string?> CheckAsync(IFormFile file, Guid? documentId, CancellationToken cancellationToken = default) =>
        CheckAsync(file.OpenReadStream, file.Length, file.FileName, documentId, cancellationToken);

    public async Task<string?> CheckAsync(Func<Stream> open, long length, string fileName, Guid? documentId, CancellationToken cancellationToken = default)
    {
        string? refusal = await FileContentCheck.CheckAsync(fileName, length, open, cancellationToken);
        if (refusal != null)
        {
            await RecordAsync(TypeAnomalie.FichierInterdit, $"Fichier refusé ({refusal.TrimEnd('.')}) : « {FileContentValidator.DisplayName(fileName)} ».", documentId, cancellationToken);
            return refusal;
        }

        if (!scanner.IsEnabled) return null;

        // The scan works on a LOCAL copy (never on the share), removed in every case.
        string local = Path.Combine(Path.GetTempPath(), "ged_scan_" + Guid.NewGuid().ToString("N") + AllowedFileTypes.SafeExtension(fileName));
        try
        {
            ScanVerdict verdict;
            try
            {
                await using (var source = open())
                await using (var copy = new FileStream(local, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await source.CopyToAsync(copy, cancellationToken);

                verdict = await scanner.ScanAsync(local, cancellationToken);
            }
            catch (IOException ex) when (AntivirusInfection.IsInfection(ex))
            {
                verdict = ScanVerdict.Threat; // a real-time antivirus refused the copy itself
            }
            switch (verdict)
            {
                case ScanVerdict.Clean:
                    return null;
                case ScanVerdict.Threat:
                    await RecordAsync(TypeAnomalie.FichierInterdit, $"Menace détectée par l'antivirus dans « {FileContentValidator.DisplayName(fileName)} » : fichier refusé.", documentId, cancellationToken, alert: true);
                    return "Le fichier a été refusé par l'analyse antivirus.";
                default:
                    await RecordAsync(TypeAnomalie.FichierInterdit, "L'analyse antivirus n'a pas pu être effectuée : fichier refusé par précaution.", documentId, cancellationToken);
                    return "L'analyse antivirus est momentanément indisponible : le fichier n'a pas été accepté. Réessayez plus tard.";
            }
        }
        finally
        {
            try { File.Delete(local); } catch (IOException) { }
        }
    }

    private async Task RecordAsync(TypeAnomalie type, string description, Guid? documentId, CancellationToken ct, bool alert = false)
    {
        try
        {
            var employe = await currentUser.GetEmployeAsync();
            context.AnomaliesLog.Add(new AnomalieLog
            {
                TypeAnomalie = type, Description = description, DateHeure = time.GetLocalNow().DateTime,
                EstResolue = false, EmployeId = employe?.Id, DocumentId = documentId
            });
            await context.SaveChangesAsync(ct);

            if (alert && !string.IsNullOrWhiteSpace(security.Value.AlertEmail))
                await mailQueue.EnfilerAsync(security.Value.AlertEmail, "[GED] ALERTE : fichier infecté refusé", description, ct: ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The upload refusal could not be recorded.");
        }
    }
}
