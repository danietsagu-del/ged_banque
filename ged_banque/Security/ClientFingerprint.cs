using System.Security.Cryptography;

namespace ged_banque.Security;

/// <summary>
/// The SHA-256 fingerprint the browser computed of the chosen file, compared with the one the server computes of what it received. A
/// browser without JavaScript (or without Web Crypto) sends none: the server's own hash then stands.
/// </summary>
public static class ClientFingerprint
{
    public const string Mismatch = "Le fichier reçu ne correspond pas au fichier choisi : renvoyez-le.";
    public const string Malformed = "Empreinte invalide.";

    /// <summary>Null when nothing was declared or the declaration equals the server's hash (any case), otherwise the French reason.</summary>
    public static string? Error(string? declaredHex, string serverHex)
    {
        if (string.IsNullOrEmpty(declaredHex)) return null;
        if (!IsSha256Hex(declaredHex)) return Malformed;
        return string.Equals(declaredHex, serverHex, StringComparison.OrdinalIgnoreCase) ? null : Mismatch;
    }

    /// <summary>
    /// The same rule for an upload: the file is only read (and hashed) when a fingerprint was declared, and a malformed declaration
    /// is refused without reading it. Each call of <paramref name="open"/> gives a fresh stream at position 0.
    /// </summary>
    public static async Task<string?> ErrorAsync(string? declaredHex, Func<Stream> open, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(declaredHex)) return null;
        if (!IsSha256Hex(declaredHex)) return Malformed;

        await using var stream = open();
        string serverHex = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
        return Error(declaredHex, serverHex);
    }

    /// <summary>
    /// The description of the anomaly a refusal records, or null when it records none. Only a mismatch does: the bytes received
    /// differ from the bytes the browser hashed (damaged on the way, or altered). A malformed declaration is a broken form, not
    /// evidence about the file.
    /// </summary>
    public static string? AnomalyFor(string? error, string fileName) => error == Mismatch
        ? $"Le fichier reçu « {fileName} » ne correspond pas à l'empreinte calculée dans le navigateur (altéré en route ou modifié) : envoi refusé."
        : null;

    private static bool IsSha256Hex(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);
}
