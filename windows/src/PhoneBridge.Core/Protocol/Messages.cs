namespace PhoneBridge.Core.Protocol;

// Message bodies from docs/PROTOCOL.md. The envelope fields (type, id, replyTo) are handled by
// MessageSerializer, so they do not appear here. Property names serialize as camelCase.

/// <summary>Marker for every message body.</summary>
public interface IMessage;

// ---------------------------------------------------------------- session

public sealed record Hello : IMessage
{
    public int Protocol { get; init; } = ProtocolConstants.Version;
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public string Platform { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public string? Model { get; init; }
    public string? OsVersion { get; init; }
    public string? BluetoothName { get; init; }
    public string? BluetoothAddress { get; init; }
    public List<string>? Features { get; init; }
    public string? Intent { get; init; }
    public bool? Paired { get; init; }
}

public sealed record PairCommit(string Commitment) : IMessage;
public sealed record PairNonce(string Nonce) : IMessage;
public sealed record PairReveal(string Nonce) : IMessage;
public sealed record PairConfirm(bool Accepted) : IMessage;

public sealed record Ping : IMessage;
public sealed record Pong : IMessage;
public sealed record Ack : IMessage;
public sealed record Unpair : IMessage;

public sealed record ErrorMessage(string Code, string? Message = null) : IMessage;

// ---------------------------------------------------------------- calls

public sealed record CallInfo
{
    public string Id { get; init; } = "";
    public string State { get; init; } = CallStates.Disconnected;
    public string Direction { get; init; } = CallDirections.Unknown;
    public string? Number { get; init; }
    public string? Name { get; init; }
    public string? Photo { get; init; }
    public long StartedAt { get; init; }
    public long? ConnectedAt { get; init; }
}

public sealed record CallStateMessage(List<CallInfo> Calls) : IMessage;
public sealed record CallEnded(string Id, string? Number, string? Name, bool Missed, long DurationSec) : IMessage;
public sealed record CallAnswer(string? CallId = null) : IMessage;
public sealed record CallReject(string? CallId = null) : IMessage;
public sealed record CallHangup(string? CallId = null) : IMessage;
public sealed record CallDial(string Number) : IMessage;
public sealed record CallMute(bool Muted) : IMessage;

// ---------------------------------------------------------------- contacts and call log

public sealed record ContactsGet : IMessage;
public sealed record ContactPhone(string Number, string? Label = null);
public sealed record Contact
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public List<ContactPhone> Numbers { get; init; } = [];
    public bool Starred { get; init; }
    public bool HasPhoto { get; init; }
}
public sealed record ContactsList(List<Contact> Contacts) : IMessage;
public sealed record ContactPhotoGet(string ContactId) : IMessage;
public sealed record ContactPhoto(string ContactId, string? Photo) : IMessage;

public sealed record CallLogGet(int Limit = 100) : IMessage;
public sealed record CallLogEntry
{
    public string Id { get; init; } = "";
    public string? Number { get; init; }
    public string? Name { get; init; }
    public string Type { get; init; } = "unknown";
    public long Date { get; init; }
    public long Duration { get; init; }
}
public sealed record CallLogList(List<CallLogEntry> Entries) : IMessage;
public sealed record CallLogChanged : IMessage;

// ---------------------------------------------------------------- sms

public sealed record SmsThreadsGet(int Limit = 50) : IMessage;
public sealed record SmsThread
{
    public long ThreadId { get; init; }
    public List<string> Addresses { get; init; } = [];
    public List<string?> Names { get; init; } = [];
    public string? Snippet { get; init; }
    public long Date { get; init; }
    public int Unread { get; init; }
    public bool LastFromMe { get; init; }
    public int? MessageCount { get; init; }
}
public sealed record SmsThreads(List<SmsThread> Threads) : IMessage;

public sealed record SmsMessagesGet(long ThreadId, int Limit = 50, long? Before = null) : IMessage;
public sealed record SmsMessage
{
    public string Id { get; init; } = "";
    public long ThreadId { get; init; }
    public string? Address { get; init; }
    public string? Body { get; init; }
    public long Date { get; init; }
    public string Box { get; init; } = "inbox";
    public bool Read { get; init; }
    public string Kind { get; init; } = "sms";
    public bool HasAttachment { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFromMe => Box is "sent" or "outbox" or "failed" or "queued";
}
public sealed record SmsMessages(long ThreadId, List<SmsMessage> Messages) : IMessage;
public sealed record SmsSend(List<string> Addresses, string Body) : IMessage;
public sealed record SmsSendResult(bool Ok, string? Error = null) : IMessage;
public sealed record SmsReceived(SmsMessage Message, string? Name) : IMessage;
public sealed record SmsChanged(long? ThreadId = null) : IMessage;

// ---------------------------------------------------------------- notifications

public sealed record NotificationAction(int Index, string Title, bool IsReply);
public sealed record PhoneNotification
{
    public string Key { get; init; } = "";
    public string PackageName { get; init; } = "";
    public string AppName { get; init; } = "";
    public string? Title { get; init; }
    public string? Text { get; init; }
    public string? SubText { get; init; }
    public long Time { get; init; }
    public string? Icon { get; init; }
    public string? LargeIcon { get; init; }
    public List<NotificationAction> Actions { get; init; } = [];
    public bool Clearable { get; init; } = true;
    public string? Category { get; init; }
    public bool FromSmsApp { get; init; }
}
public sealed record NotifPosted(PhoneNotification Notification) : IMessage;
public sealed record NotifRemoved(string Key) : IMessage;
public sealed record NotifListGet : IMessage;
public sealed record NotifList(List<PhoneNotification> Notifications) : IMessage;
public sealed record NotifDismiss(string Key) : IMessage;
public sealed record NotifAction(string Key, int Index) : IMessage;
public sealed record NotifReply(string Key, int Index, string Text) : IMessage;

// ---------------------------------------------------------------- status

public sealed record BluetoothStatus
{
    public bool Enabled { get; init; }
    public bool? PcBonded { get; init; }
    public bool? HfpConnected { get; init; }
}

public sealed record DeviceStatus : IMessage
{
    public int? Battery { get; init; }
    public bool? Charging { get; init; }
    public Dictionary<string, bool>? Permissions { get; init; }
    public BluetoothStatus? Bluetooth { get; init; }
    public string? DefaultSmsPackage { get; init; }
}

// ---------------------------------------------------------------- discovery (UDP, not framed)

public sealed record DiscoverProbe
{
    public string Type { get; init; } = "discover";
    public int Protocol { get; init; } = ProtocolConstants.Version;
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public bool Pairing { get; init; }
}

public sealed record DiscoverAnnounce
{
    public string Type { get; init; } = "announce";
    public int Protocol { get; init; } = ProtocolConstants.Version;
    public string DeviceId { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public int Port { get; init; } = ProtocolConstants.TcpPort;
    public bool Pairing { get; init; }
}
