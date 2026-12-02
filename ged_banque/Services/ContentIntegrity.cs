using System.Security.Cryptography;
using ged_banque.Data;
using ged_banque.Models;
using ged_banque.Models.Enums;
using Microsoft.EntityFrameworkCore;

namespace ged_banque.Services;

/// <summary>A file whose SHA-256 differs from the one recorded when it was written: it is never served.</summary>
public sealed class ContentHashMismatchException(string message) : Exception(message);

/// <summary>Hashing helpers shared by every flow that writes or reads stored files (plan 2.1, "Intégrité du contenu").</summary>
public static class ContentIntegrity
{
    public static async Task<string> HashAsync(Stream stream, CancellationToken cancellationToken = default) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));

    /// <summary>Copies a stream and returns the SHA-256 of what was copied, in one pass.</summary>
    public static async Task<string> CopyAndHashAsync(Stream source, Stream target, CancellationToken cancellationToken = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>A row without a recorded hash (legacy, not yet filled) cannot be checked: it is accepted, and reported by the fill tool.</summary>
    public static bool Matches(string? recorded, string actual) =>
        string.IsNullOrEmpty(recorded) || string.Equals(recorded, actual, StringComparison.OrdinalIgnoreCase);
}

public interface IVersionFileResolver
{
    /// <summary>
    /// The logical path where the file of a version really is: the recorded path, else the same file in the neighbouring space
    /// (document/ and archive/ differ only by their first segment, e.g. after an interrupted move or a share restored from an
    /// older copy). Null when it is in neither. Using the neighbour is recorded as an <see cref="TypeAnomalie.IncoherenceStockage"/>.
    /// </summary>
    Task<string?> ResolveAsync(VersionDocument version, string documentReference);
}

public sealed class VersionFileResolver(
    IStockageFichiers storage, IServiceScopeFactory scopes, TimeProvider time, ILogger<VersionFileResolver> logger) : IVersionFileResolver
{
    public async Task<string?> ResolveAsync(VersionDocument version, string documentReference)
    {
        var recorded = version.CheminFichier.Replace('\\', '/');
        if (storage.Existe(recorded)) return recorded;

        var neighbour = Neighbour(recorded);
        if (neighbour is null || !storage.Existe(neighbour)) return null;

        logger.LogWarning("Version {Version} of {Reference}: file found in the neighbouring space instead of its recorded path.", version.NumeroVersion, documentReference);
        await RecordAnomalyAsync(version, documentReference, recorded, neighbour);
        return neighbour;
    }

    internal static string? Neighbour(string logicalPath)
    {
        var documents = EspaceStockage.Documents + "/";
        var archives = EspaceStockage.Archives + "/";
        if (logicalPath.StartsWith(documents, StringComparison.OrdinalIgnoreCase)) return archives + logicalPath[documents.Length..];
        if (logicalPath.StartsWith(archives, StringComparison.OrdinalIgnoreCase)) return documents + logicalPath[archives.Length..];
        return null;
    }

    // Written through its own scope and context: the caller's context may hold unrelated pending changes that must not be saved here.
    private async Task RecordAnomalyAsync(VersionDocument version, string reference, string recorded, string found)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var description = $"« {reference} » v{version.NumeroVersion} : fichier trouvé dans {found} au lieu de {recorded}. Lancer « Réparer » depuis la page Cohérence.";
            if (await db.AnomaliesLog.AnyAsync(a => a.Description == description && !a.EstResolue)) return; // one open report is enough

            db.AnomaliesLog.Add(new AnomalieLog
            {
                Description = description, DateHeure = time.GetLocalNow().DateTime, TypeAnomalie = TypeAnomalie.IncoherenceStockage,
                DocumentId = version.DocumentId, EstResolue = false
            });
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The storage inconsistency could not be recorded.");
        }
    }
}
