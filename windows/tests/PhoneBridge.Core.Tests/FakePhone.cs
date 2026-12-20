using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;

namespace PhoneBridge.Core.Tests;

/// <summary>A minimal phone-side client used to drive the server in tests.</summary>
internal sealed class FakePhone : IAsyncDisposable
{
    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;

    private FakePhone(TcpClient tcp, SslStream ssl, DeviceIdentity identity, byte[] pcFingerprint)
    {
        _tcp = tcp;
        _ssl = ssl;
        Identity = identity;
        PcFingerprint = pcFingerprint;
    }

    public DeviceIdentity Identity { get; }
    public byte[] PcFingerprint { get; }

    public static async Task<FakePhone> ConnectAsync(int port, DeviceIdentity identity, bool sendClientCertificate = true)
    {
        var tcp = new TcpClient();
        await tcp.ConnectAsync("127.0.0.1", port);
        var ssl = new SslStream(tcp.GetStream(), false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "phonebridge",
            ClientCertificates = sendClientCertificate ? new X509CertificateCollection { identity.Certificate } : null,
            LocalCertificateSelectionCallback = (_, _, _, _, _) => sendClientCertificate ? identity.Certificate : null!,
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        });
        return new FakePhone(tcp, ssl, identity, Fingerprints.Of(ssl.RemoteCertificate!));
    }

    public Hello HelloFor(string intent) => new()
    {
        DeviceId = Identity.DeviceId,
        DeviceName = "Test Phone",
        Platform = Platforms.Android,
        AppVersion = "test",
        Model = "Pixel Test",
        BluetoothName = "Test Phone BT",
        Intent = intent,
    };

    public Task SendAsync(IMessage message, int? id = null, int? replyTo = null) =>
        FrameCodec.WriteAsync(_ssl, ProtocolConstants.FrameKindJson, MessageSerializer.Serialize(message, id, replyTo));

    public async Task<Envelope> ReadAsync(int timeoutMs = 5000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var frame = await FrameCodec.ReadAsync(_ssl, cts.Token) ?? throw new EndOfStreamException();
        return MessageSerializer.Deserialize(frame.Payload);
    }

    /// <summary>Reads until a message of type T arrives, answering pings on the way.</summary>
    public async Task<(T Body, Envelope Envelope)> ReadUntilAsync<T>(int timeoutMs = 5000) where T : class, IMessage
    {
        while (true)
        {
            var envelope = await ReadAsync(timeoutMs);
            if (envelope.Body is T body) return (body, envelope);
            if (envelope.Body is Ping) await SendAsync(new Pong());
        }
    }

    /// <summary>Runs the phone side of pairing up to (not including) the confirmation. Returns the code.</summary>
    public async Task<string> StartPairingAsync(byte[]? overrideNonceForReveal = null)
    {
        await SendAsync(HelloFor(Intents.Pair));
        var pcHello = (await ReadAsync()).As<Hello>()!;
        Assert.Equal(Platforms.Windows, pcHello.Platform);

        var nonceA = PairingMath.NewNonce();
        var commitment = PairingMath.Commitment(Identity.Fingerprint, PcFingerprint, nonceA);
        await SendAsync(new PairCommit(Convert.ToBase64String(commitment)));
        var nonceB = Convert.FromBase64String((await ReadAsync()).As<PairNonce>()!.Nonce);
        await SendAsync(new PairReveal(Convert.ToBase64String(overrideNonceForReveal ?? nonceA)));
        return PairingMath.Code(Identity.Fingerprint, PcFingerprint, nonceA, nonceB);
    }

    public async ValueTask DisposeAsync()
    {
        await _ssl.DisposeAsync();
        _tcp.Dispose();
    }
}
