namespace ged_banque.Security;

/// <summary>
/// The content checks of a file, without side effects: the first bytes must match the extension (<see cref="FileContentValidator"/>),
/// then an Office file must pass <see cref="OfficeContainerCheck"/>. Used by the upload gate (before the antivirus) and by the
/// analysis of an import.
/// </summary>
public static class FileContentCheck
{
    private const int HeaderBytes = 16;

    /// <summary>Null when the content is acceptable, otherwise the French reason. Each call of <paramref name="open"/> gives a fresh stream at position 0.</summary>
    public static async Task<string?> CheckAsync(string fileName, long length, Func<Stream> open, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[HeaderBytes];
        int read = 0;
        await using (var stream = open())
        {
            while (read < header.Length)
            {
                int n = await stream.ReadAsync(header.AsMemory(read), cancellationToken);
                if (n == 0) break;
                read += n;
            }
        }

        string? refusal = FileContentValidator.Validate(fileName, header.AsSpan(0, read), length);
        if (refusal != null || !OfficeContainerCheck.Applies(fileName)) return refusal;

        await using var content = open();
        return OfficeContainerCheck.Check(fileName, content);
    }
}
