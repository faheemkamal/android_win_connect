using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace PhoneBridge.Core.Security;

/// <summary>
/// This device's stable id plus its self-signed ECDSA P-256 TLS certificate (with private key).
/// Persist it with <see cref="ExportPkcs12"/> and restore it with <see cref="Load"/>.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    private readonly byte[] _pkcs12;

    private DeviceIdentity(string deviceId, X509Certificate2 certificate, byte[] pkcs12)
    {
        DeviceId = deviceId;
        Certificate = certificate;
        _pkcs12 = pkcs12;
        Fingerprint = Fingerprints.Of(certificate);
    }

    public string DeviceId { get; }
    public X509Certificate2 Certificate { get; }
    public byte[] Fingerprint { get; }

    public static DeviceIdentity Create(string? deviceId = null)
    {
        deviceId ??= Guid.NewGuid().ToString("N");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=PhoneBridge {deviceId}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
        // Re-import through PKCS#12: Windows Schannel cannot use the ephemeral key that
        // CreateSelfSigned produces for a TLS server certificate.
        return Load(deviceId, cert.Export(X509ContentType.Pkcs12));
    }

    public static DeviceIdentity Load(string deviceId, byte[] pkcs12)
    {
        var cert = X509CertificateLoader.LoadPkcs12(pkcs12, password: null, X509KeyStorageFlags.Exportable);
        if (!cert.HasPrivateKey)
        {
            cert.Dispose();
            throw new CryptographicException("The stored identity has no private key");
        }
        return new DeviceIdentity(deviceId, cert, pkcs12);
    }

    public byte[] ExportPkcs12() => (byte[])_pkcs12.Clone();

    public void Dispose() => Certificate.Dispose();
}

public static class Fingerprints
{
    public static byte[] Of(X509Certificate certificate) => SHA256.HashData(certificate.GetRawCertData());

    public static string ToBase64(byte[] fingerprint) => Convert.ToBase64String(fingerprint);

    /// <summary>Human-readable form for logs and settings, e.g. "3F:A2:…".</summary>
    public static string ToDisplay(byte[] fingerprint) => Convert.ToHexString(fingerprint.AsSpan(0, Math.Min(8, fingerprint.Length)))
        .Chunk(2).Select(c => new string(c)).Aggregate((a, b) => a + ":" + b);

    public static bool Equal(byte[] a, byte[] b) => CryptographicOperations.FixedTimeEquals(a, b);
}
