using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PhoneBridge.Core.Protocol;

/// <summary>A decoded message plus its envelope fields. <see cref="Body"/> is null for unknown types.</summary>
public sealed record Envelope(string Type, IMessage? Body, int? Id = null, int? ReplyTo = null, JsonObject? Raw = null)
{
    public T? As<T>() where T : class, IMessage => Body as T;
}

/// <summary>Maps message types to CLR types and handles the flat JSON envelope.</summary>
public static class MessageSerializer
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Messages are never embedded in HTML, so keep '+', '<', emoji etc. readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<string, Type> ByName = new()
    {
        ["hello"] = typeof(Hello),
        ["pair.commit"] = typeof(PairCommit),
        ["pair.nonce"] = typeof(PairNonce),
        ["pair.reveal"] = typeof(PairReveal),
        ["pair.confirm"] = typeof(PairConfirm),
        ["ping"] = typeof(Ping),
        ["pong"] = typeof(Pong),
        ["ack"] = typeof(Ack),
        ["error"] = typeof(ErrorMessage),
        ["unpair"] = typeof(Unpair),

        ["call.state"] = typeof(CallStateMessage),
        ["call.ended"] = typeof(CallEnded),
        ["call.answer"] = typeof(CallAnswer),
        ["call.reject"] = typeof(CallReject),
        ["call.hangup"] = typeof(CallHangup),
        ["call.dial"] = typeof(CallDial),
        ["call.mute"] = typeof(CallMute),

        ["contacts.get"] = typeof(ContactsGet),
        ["contacts.list"] = typeof(ContactsList),
        ["contact.photo.get"] = typeof(ContactPhotoGet),
        ["contact.photo"] = typeof(ContactPhoto),
        ["calllog.get"] = typeof(CallLogGet),
        ["calllog.list"] = typeof(CallLogList),
        ["calllog.changed"] = typeof(CallLogChanged),

        ["sms.threads.get"] = typeof(SmsThreadsGet),
        ["sms.threads"] = typeof(SmsThreads),
        ["sms.messages.get"] = typeof(SmsMessagesGet),
        ["sms.messages"] = typeof(SmsMessages),
        ["sms.send"] = typeof(SmsSend),
        ["sms.sendResult"] = typeof(SmsSendResult),
        ["sms.received"] = typeof(SmsReceived),
        ["sms.changed"] = typeof(SmsChanged),

        ["notif.posted"] = typeof(NotifPosted),
        ["notif.removed"] = typeof(NotifRemoved),
        ["notif.list.get"] = typeof(NotifListGet),
        ["notif.list"] = typeof(NotifList),
        ["notif.dismiss"] = typeof(NotifDismiss),
        ["notif.action"] = typeof(NotifAction),
        ["notif.reply"] = typeof(NotifReply),

        ["status"] = typeof(DeviceStatus),
    };

    private static readonly Dictionary<Type, string> ByType = ByName.ToDictionary(kv => kv.Value, kv => kv.Key);

    public static string TypeNameOf(Type type) =>
        ByType.TryGetValue(type, out var name) ? name : throw new ArgumentException($"{type.Name} is not a registered message type");

    public static bool IsKnownType(string type) => ByName.ContainsKey(type);

    public static byte[] Serialize(IMessage body, int? id = null, int? replyTo = null)
    {
        var obj = new JsonObject { ["type"] = TypeNameOf(body.GetType()) };
        if (id is not null) obj["id"] = id.Value;
        if (replyTo is not null) obj["replyTo"] = replyTo.Value;
        var fields = JsonSerializer.SerializeToNode(body, body.GetType(), Options) as JsonObject;
        if (fields is not null)
        {
            foreach (var (key, value) in fields.ToList())
            {
                fields.Remove(key);
                if (key is "type" or "id" or "replyTo") continue;
                obj[key] = value;
            }
        }
        return JsonSerializer.SerializeToUtf8Bytes(obj, Options);
    }

    public static Envelope Deserialize(ReadOnlySpan<byte> utf8Json)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(utf8Json);
        }
        catch (JsonException e)
        {
            throw new ProtocolException($"Malformed JSON message: {e.Message}");
        }
        if (node is not JsonObject obj)
            throw new ProtocolException("A message must be a JSON object");
        if (obj["type"] is not JsonValue typeValue || !typeValue.TryGetValue<string>(out var type) || string.IsNullOrEmpty(type))
            throw new ProtocolException("A message must have a string 'type'");

        int? id = ReadInt(obj["id"]);
        int? replyTo = ReadInt(obj["replyTo"]);

        if (!ByName.TryGetValue(type, out var clrType))
            return new Envelope(type, null, id, replyTo, obj);

        try
        {
            var body = (IMessage?)obj.Deserialize(clrType, Options)
                ?? throw new ProtocolException($"Empty body for '{type}'");
            return new Envelope(type, body, id, replyTo, obj);
        }
        catch (JsonException e)
        {
            throw new ProtocolException($"Invalid '{type}' message: {e.Message}");
        }
    }

    private static int? ReadInt(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
}
