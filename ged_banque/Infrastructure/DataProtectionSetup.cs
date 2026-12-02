using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;

namespace ged_banque.Infrastructure;

public static class DataProtectionSetup
{
    /// <summary>Fixed application name: every host sharing the key folder reads the same tokens and cookies.</summary>
    public const string ApplicationName = "ged_banque";

    /// <summary>
    /// Data Protection shared by the site and by the break-glass command (they must read each other's tokens).
    /// With a key folder the key ring is persisted there; without one (Development) the framework default applies.
    /// Outside Development the keys are protected with DPAPI-NG (<c>DataProtection:ProtectionDescriptor</c>).
    /// </summary>
    public static IServiceCollection AddAppDataProtection(this IServiceCollection services, string? keysPath, string? protectionDescriptor = null)
    {
        var builder = services.AddDataProtection().SetApplicationName(ApplicationName);

        // A template marker is not a folder: the startup validation refuses it with a clear message right after.
        if (!string.IsNullOrWhiteSpace(keysPath) && !keysPath.Contains(ged_banque.Options.StartupConfigurationValidator.Placeholder, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(keysPath);
            builder.PersistKeysToFileSystem(new DirectoryInfo(keysPath));

            // The keys on disk are encrypted for an AD group (DPAPI-NG): a copy of the folder is useless elsewhere.
            if (!string.IsNullOrWhiteSpace(protectionDescriptor) && OperatingSystem.IsWindows())
                builder.ProtectKeysWithDpapiNG(protectionDescriptor, DpapiNGProtectionDescriptorFlags.None);
        }

        return services;
    }
}
