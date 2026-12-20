using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;

namespace PhoneBridge.Core.Tests;

public class CodecTests
{
    [Fact]
    public async Task FramesRoundTripThroughAStream()
    {
        using var stream = new MemoryStream();
        await FrameCodec.WriteAsync(stream, 1, "{\"type\":\"ping\"}"u8.ToArray());
        await FrameCodec.WriteAsync(stream, 7, new byte[] { 1, 2, 3 });
        await FrameCodec.WriteAsync(stream, 1, Array.Empty<byte>());
        stream.Position = 0;

        var a = await FrameCodec.ReadAsync(stream);
        var b = await FrameCodec.ReadAsync(stream);
        var c = await FrameCodec.ReadAsync(stream);
        var end = await FrameCodec.ReadAsync(stream);

        Assert.Equal("{\"type\":\"ping\"}", Encoding.UTF8.GetString(a!.Value.Payload));
        Assert.Equal(7, b!.Value.Kind);
        Assert.Equal(new byte[] { 1, 2, 3 }, b.Value.Payload);
        Assert.Empty(c!.Value.Payload);
        Assert.Null(end);
    }

    [Fact]
    public async Task OversizedFrameIsRejectedBeforeAllocating()
    {
        var header = new byte[5];
        BinaryPrimitives.WriteUInt32BigEndian(header, ProtocolConstants.MaxFramePayload + 1u);
        header[4] = 1;
        await Assert.ThrowsAsync<ProtocolException>(() => FrameCodec.ReadAsync(new MemoryStream(header)));
    }

    [Fact]
    public async Task TruncatedFrameThrows()
    {
        var frame = FrameCodec.Encode(1, "{\"type\":\"ping\"}"u8);
        await Assert.ThrowsAsync<EndOfStreamException>(() => FrameCodec.ReadAsync(new MemoryStream(frame[..10])));
    }

    [Fact]
    public void EnvelopeFieldsAreWrittenFlat()
    {
        var json = Encoding.UTF8.GetString(MessageSerializer.Serialize(new CallDial("+1555"), id: 3));
        Assert.Equal("{\"type\":\"call.dial\",\"id\":3,\"number\":\"+1555\"}", json);

        var ack = Encoding.UTF8.GetString(MessageSerializer.Serialize(new Ack(), replyTo: 3));
        Assert.Equal("{\"type\":\"ack\",\"replyTo\":3}", ack);
    }

    [Fact]
    public void NullsAreOmittedAndUnknownFieldsIgnored()
    {
        var json = Encoding.UTF8.GetString(MessageSerializer.Serialize(new CallAnswer()));
        Assert.Equal("{\"type\":\"call.answer\"}", json);

        var envelope = MessageSerializer.Deserialize("{\"type\":\"call.dial\",\"number\":\"1\",\"extra\":true}"u8);
        Assert.Equal("1", envelope.As<CallDial>()!.Number);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"notype\":1}")]
    [InlineData("{\"type\":5}")]
    [InlineData("not json")]
    [InlineData("{\"type\":\"call.state\",\"calls\":\"wrong\"}")]
    public void MalformedMessagesThrowProtocolException(string json)
    {
        Assert.Throws<ProtocolException>(() => MessageSerializer.Deserialize(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void IdentityRoundTripsThroughPkcs12()
    {
        using var identity = DeviceIdentity.Create("pc-test");
        Assert.True(identity.Certificate.HasPrivateKey);
        Assert.Equal("CN=PhoneBridge pc-test", identity.Certificate.Subject);
        Assert.NotNull(identity.Certificate.GetECDsaPublicKey());

        using var restored = DeviceIdentity.Load("pc-test", identity.ExportPkcs12());
        Assert.Equal(identity.Fingerprint, restored.Fingerprint);
        Assert.Equal(SHA256.HashData(identity.Certificate.RawData), restored.Fingerprint);
        Assert.True(restored.Certificate.HasPrivateKey);
    }

    [Fact]
    public void CodesAreSixDigitsAndFormatted()
    {
        var code = PairingMath.Code(PairingMath.NewNonce(), PairingMath.NewNonce(), PairingMath.NewNonce(), PairingMath.NewNonce());
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Equal("137 293", PairingMath.FormatCode("137293"));
    }
}
