namespace PhoneBridge.Core.Protocol;

/// <summary>Fixed values from docs/PROTOCOL.md.</summary>
public static class ProtocolConstants
{
    public const int Version = 1;
    public const int TcpPort = 48170;
    public const int UdpPort = 48171;

    public const int FrameHeaderSize = 5;
    public const int MaxFramePayload = 16 * 1024 * 1024;
    public const byte FrameKindJson = 1;

    public static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan DeadTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan PairingTimeout = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(30);
}

public static class Intents
{
    public const string Connect = "connect";
    public const string Pair = "pair";
}

public static class Platforms
{
    public const string Android = "android";
    public const string Windows = "windows";
}

public static class ErrorCodes
{
    public const string NotPaired = "not_paired";
    public const string NotInPairingMode = "not_in_pairing_mode";
    public const string PairingFailed = "pairing_failed";
    public const string PermissionDenied = "permission_denied";
    public const string Unsupported = "unsupported";
    public const string BadRequest = "bad_request";
    public const string Failed = "failed";
    public const string NoCall = "no_call";
}

public static class CallStates
{
    public const string Ringing = "ringing";
    public const string Dialing = "dialing";
    public const string Active = "active";
    public const string Holding = "holding";
    public const string Disconnected = "disconnected";
}

public static class CallDirections
{
    public const string Incoming = "incoming";
    public const string Outgoing = "outgoing";
    public const string Unknown = "unknown";
}
