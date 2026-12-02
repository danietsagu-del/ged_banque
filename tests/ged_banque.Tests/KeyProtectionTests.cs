using ged_banque.Tests.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ged_banque.Tests;

/// <summary>Plan item 3.3: the key ring on disk is encrypted with DPAPI-NG, and still works for those who may read it.</summary>
public sealed class KeyProtectionTests
{
    [Fact]
    public async Task With_a_protection_descriptor_the_key_files_hold_no_plain_key_material_and_still_decrypt()
    {
        await using var host = await IsolatedHost.CreateAsync(new Dictionary<string, string> { ["DataProtection:ProtectionDescriptor"] = "LOCAL=user" });
        _ = host.Factory.Server;
        var protector = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");

        var sealedText = protector.Protect("secret");

        Assert.Equal("secret", protector.Unprotect(sealedText));
        var keyFiles = Directory.GetFiles(host.KeysFolder, "key-*.xml");
        Assert.NotEmpty(keyFiles);
        foreach (var file in keyFiles)
        {
            var xml = await File.ReadAllTextAsync(file);
            Assert.Contains("encryptedKey", xml);
            Assert.DoesNotContain("<masterKey", xml.Replace("encryptedKey", "")); // no plain master key element left
        }
    }

    [Fact]
    public async Task Without_a_descriptor_development_keeps_working_with_an_unprotected_ring()
    {
        await using var host = await IsolatedHost.CreateAsync();
        _ = host.Factory.Server;
        var protector = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("test");

        Assert.Equal("x", protector.Unprotect(protector.Protect("x")));
    }
}
