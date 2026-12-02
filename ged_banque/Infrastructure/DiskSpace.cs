using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace ged_banque.Infrastructure;

/// <summary>
/// Free and total space of the volume holding a path, UNC shares included (DriveInfo cannot do that). Values are cached
/// for five minutes: a health probe called every few seconds must not hammer the file server.
/// </summary>
public sealed class DiskSpace(TimeProvider time)
{
    public static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, (long Free, long Total)? Value)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public (long Free, long Total)? Measure(string path)
    {
        var now = time.GetUtcNow();
        if (_cache.TryGetValue(path, out var cached) && now - cached.At < CacheDuration)
            return cached.Value;

        var value = MeasureNow(path);
        _cache[path] = (now, value);
        return value;
    }

    private static (long Free, long Total)? MeasureNow(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path)) return null;

        // The API wants a directory with a trailing separator; walk up to the first one that exists.
        var directory = Path.GetFullPath(path);
        while (!Directory.Exists(directory))
        {
            var parent = Path.GetDirectoryName(directory.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent)) return null;
            directory = parent;
        }

        if (!directory.EndsWith(Path.DirectorySeparatorChar)) directory += Path.DirectorySeparatorChar;
        return GetDiskFreeSpaceExW(directory, out var freeToCaller, out var total, out _)
            ? ((long)freeToCaller, (long)total)
            : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceExW(string directoryName, out ulong freeToCaller, out ulong total, out ulong totalFree);
}
