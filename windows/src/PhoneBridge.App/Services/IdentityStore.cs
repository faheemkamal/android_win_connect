using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.Core.Security;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.Services;

/// <summary>
/// The PC's TLS identity (id + certificate + private key), encrypted with DPAPI so only this
/// Windows user can read it.
/// </summary>
public static class IdentityStore
{
    private static readonly byte[] Entropy = "PhoneBridge identity v1"u8.ToArray();

    private sealed record Stored(string DeviceId, string Pkcs12);

    public static DeviceIdentity LoadOrCreate(ILog log)
    {
        if (File.Exists(AppPaths.Identity))
        {
            try
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(AppPaths.Identity), Entropy, DataProtectionScope.CurrentUser);
                var stored = JsonSerializer.Deserialize<Stored>(plain) ?? throw new InvalidDataException("empty identity");
                return DeviceIdentity.Load(stored.DeviceId, Convert.FromBase64String(stored.Pkcs12));
            }
            catch (Exception e)
            {
                log.Warn("The stored identity could not be read; creating a new one (phones must pair again)", e);
            }
        }

        var identity = DeviceIdentity.Create();
        var json = JsonSerializer.SerializeToUtf8Bytes(new Stored(identity.DeviceId, Convert.ToBase64String(identity.ExportPkcs12())));
        File.WriteAllBytes(AppPaths.Identity, ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser));
        log.Info($"Created PC identity {identity.DeviceId}");
        return identity;
    }
}
