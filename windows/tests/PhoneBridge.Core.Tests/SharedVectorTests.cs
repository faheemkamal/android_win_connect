using System.Text;
using System.Text.Json;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;

namespace PhoneBridge.Core.Tests;

/// <summary>Checks the vectors in protocol/test-vectors.json that the Kotlin tests also check.</summary>
public class SharedVectorTests
{
    private static readonly JsonDocument Vectors =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-vectors.json")));

    [Fact]
    public void PairingCommitmentAndCodeMatchVectors()
    {
        foreach (var v in Vectors.RootElement.GetProperty("pairing").EnumerateArray())
        {
            byte[] B(string name) => Convert.FromBase64String(v.GetProperty(name).GetString()!);
            var commitment = PairingMath.Commitment(B("fpPhone"), B("fpPc"), B("nonceA"));
            Assert.Equal(v.GetProperty("commitment").GetString(), Convert.ToBase64String(commitment));
            Assert.Equal(v.GetProperty("code").GetString(), PairingMath.Code(B("fpPhone"), B("fpPc"), B("nonceA"), B("nonceB")));
        }
    }

    [Fact]
    public void FrameEncodingMatchesVector()
    {
        foreach (var v in Vectors.RootElement.GetProperty("frames").EnumerateArray())
        {
            var json = Encoding.UTF8.GetBytes(v.GetProperty("json").GetString()!);
            var encoded = FrameCodec.Encode(ProtocolConstants.FrameKindJson, json);
            Assert.Equal(v.GetProperty("hex").GetString(), Convert.ToHexString(encoded).ToLowerInvariant());
        }
    }

    [Fact]
    public void EverySampleMessageDecodesAndRoundTrips()
    {
        foreach (var sample in Vectors.RootElement.GetProperty("messages").EnumerateArray())
        {
            var bytes = Encoding.UTF8.GetBytes(sample.GetString()!);
            var envelope = MessageSerializer.Deserialize(bytes);
            if (!MessageSerializer.IsKnownType(envelope.Type))
            {
                Assert.Null(envelope.Body);
                continue;
            }
            Assert.NotNull(envelope.Body);
            var again = MessageSerializer.Deserialize(MessageSerializer.Serialize(envelope.Body!, envelope.Id, envelope.ReplyTo));
            Assert.Equal(envelope.Type, again.Type);
            Assert.Equal(envelope.Id, again.Id);
            Assert.Equal(envelope.ReplyTo, again.ReplyTo);
            Assert.Equal(
                JsonSerializer.Serialize(envelope.Body, envelope.Body!.GetType(), MessageSerializer.Options),
                JsonSerializer.Serialize(again.Body, again.Body!.GetType(), MessageSerializer.Options));
        }
    }

    [Fact]
    public void SampleFieldsDecodeCorrectly()
    {
        var samples = Vectors.RootElement.GetProperty("messages").EnumerateArray()
            .Select(s => MessageSerializer.Deserialize(Encoding.UTF8.GetBytes(s.GetString()!))).ToList();

        var phoneHello = samples[0].As<Hello>()!;
        Assert.Equal("phone-1", phoneHello.DeviceId);
        Assert.Equal(Intents.Connect, phoneHello.Intent);
        Assert.Equal(["calls", "sms"], phoneHello.Features);

        var pcHello = samples[1].As<Hello>()!;
        Assert.True(pcHello.Paired);
        Assert.Equal("A4:C3:F0:11:22:33", pcHello.BluetoothAddress);

        var call = samples[2].As<CallStateMessage>()!.Calls.Single();
        Assert.Equal(CallStates.Ringing, call.State);
        Assert.Equal("Alice Smith", call.Name);
        Assert.Null(call.ConnectedAt);

        Assert.Equal(5, samples[3].Id);
        Assert.Equal("+15551234567", samples[3].As<CallDial>()!.Number);
        Assert.Equal(5, samples[4].ReplyTo);
        Assert.IsType<Ack>(samples[4].Body);

        var error = samples[5].As<ErrorMessage>()!;
        Assert.Equal(ErrorCodes.PermissionDenied, error.Code);

        var thread = samples[6].As<SmsThreads>()!.Threads.Single();
        Assert.Equal(42, thread.ThreadId);
        Assert.Equal(2, thread.Unread);

        var sms = samples[7].As<SmsReceived>()!;
        Assert.Equal("See you \U0001F600", sms.Message.Body);

        var notification = samples[8].As<NotifPosted>()!.Notification;
        Assert.True(notification.Actions.Single().IsReply);

        var status = samples[9].As<DeviceStatus>()!;
        Assert.Equal(82, status.Battery);
        Assert.False(status.Bluetooth!.HfpConnected);

        Assert.Equal("some.future.message", samples[10].Type);
        Assert.Null(samples[10].Body);
    }
}
