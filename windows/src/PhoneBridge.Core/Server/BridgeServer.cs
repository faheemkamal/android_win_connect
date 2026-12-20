using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using PhoneBridge.Core.Discovery;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;
using PhoneBridge.Core.Util;

namespace PhoneBridge.Core.Server;

public sealed class BridgeServerOptions
{
    public int TcpPort { get; init; } = ProtocolConstants.TcpPort;
    public int UdpPort { get; init; } = ProtocolConstants.UdpPort;
    public bool EnableDiscovery { get; init; } = true;
    public string DeviceName { get; init; } = Environment.MachineName;
    public string AppVersion { get; init; } = "0.1.0";
    public string? OsVersion { get; init; } = Environment.OSVersion.Version.ToString();
    /// <summary>Returns the PC's Bluetooth radio address ("AA:BB:CC:DD:EE:FF") if known.</summary>
    public Func<string?>? BluetoothAddressProvider { get; init; }
    /// <summary>None = let the OS pick (TLS 1.2 or 1.3).</summary>
    public SslProtocols SslProtocols { get; init; } = SslProtocols.None;
    /// <summary>Accept every pairing request without asking (tests and the interop test server only).</summary>
    public bool AutoAcceptPairing { get; init; }
    public TimeSpan DefaultPairingWindow { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// The PC side of PhoneBridge: accepts TLS connections from phones, authenticates them by pinned
/// certificate, runs pairing, answers discovery and hands out established <see cref="PhoneSession"/>s.
/// </summary>
public sealed class BridgeServer : IAsyncDisposable
{
    private readonly DeviceIdentity _identity;
    private readonly IPairedPhoneStore _store;
    private readonly BridgeServerOptions _options;
    private readonly ILog _log;
    private readonly List<PhoneSession> _sessions = [];
    private readonly CancellationTokenSource _cts = new();
    private readonly SslStreamCertificateContext _certificateContext;
    private TcpListener? _listener;
    private DiscoveryResponder? _discovery;
    private Timer? _pairingTimer;
    private DateTimeOffset _pairingUntil = DateTimeOffset.MinValue;
    private int _pairingInProgress;

    public BridgeServer(DeviceIdentity identity, IPairedPhoneStore store, BridgeServerOptions options, ILog log)
    {
        _identity = identity;
        _store = store;
        _options = options;
        _log = log;
        _certificateContext = SslStreamCertificateContext.Create(identity.Certificate, additionalCertificates: null, offline: true);
    }

    /// <summary>Raised when a paired phone is connected and authenticated. Attach message handlers here.</summary>
    public event Action<PhoneSession>? SessionStarted;
    public event Action<PhoneSession>? SessionEnded;
    /// <summary>Raised when a phone wants to pair; show the code and call Accept or Reject.</summary>
    public event Action<PairingRequest>? PairingRequested;
    public event Action<PairedPhone>? PhonePaired;
    public event Action<bool>? PairingModeChanged;

    public DeviceIdentity Identity => _identity;
    public IPairedPhoneStore Store => _store;
    public int TcpPort => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? _options.TcpPort;
    public int? DiscoveryPort => _discovery?.Port;
    public bool IsPairingMode => DateTimeOffset.Now < _pairingUntil;
    public DateTimeOffset PairingModeEndsAt => _pairingUntil;

    public IReadOnlyList<PhoneSession> Sessions
    {
        get { lock (_sessions) return _sessions.ToList(); }
    }

    public void Start()
    {
        try
        {
            // Dual-stack: accepts IPv4 and IPv6 phones on one socket.
            _listener = new TcpListener(IPAddress.IPv6Any, _options.TcpPort);
            _listener.Server.DualMode = true;
            _listener.Start();
        }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported or SocketError.SocketNotSupported)
        {
            _listener?.Server.Dispose();
            _listener = new TcpListener(IPAddress.Any, _options.TcpPort);
            _listener.Start();
        }
        _ = Task.Run(AcceptLoopAsync);
        _log.Info($"Listening on TCP {TcpPort}");

        if (_options.EnableDiscovery)
        {
            _discovery = new DiscoveryResponder(_options.UdpPort, OnProbe, _log);
            _discovery.Start();
            _log.Info($"Answering discovery on UDP {_discovery.Port}");
        }
    }

    public void StartPairingMode(TimeSpan? duration = null)
    {
        _pairingUntil = DateTimeOffset.Now + (duration ?? _options.DefaultPairingWindow);
        _pairingTimer?.Dispose();
        _pairingTimer = new Timer(_ => StopPairingMode(), null, duration ?? _options.DefaultPairingWindow, Timeout.InfiniteTimeSpan);
        _log.Info("Pairing mode on");
        PairingModeChanged?.Invoke(true);
    }

    public void StopPairingMode()
    {
        bool wasOn = IsPairingMode;
        _pairingUntil = DateTimeOffset.MinValue;
        _pairingTimer?.Dispose();
        _pairingTimer = null;
        if (wasOn)
        {
            _log.Info("Pairing mode off");
            PairingModeChanged?.Invoke(false);
        }
    }

    /// <summary>Removes a phone, telling it first if it is connected.</summary>
    public async Task UnpairAsync(string deviceId)
    {
        foreach (var session in Sessions.Where(s => s.Phone.DeviceId == deviceId))
        {
            try { await session.SendAsync(new Unpair()).ConfigureAwait(false); }
            catch (SessionClosedException) { }
            await session.CloseAsync().ConfigureAwait(false);
        }
        _store.Remove(deviceId);
    }

    private DiscoverAnnounce? OnProbe(DiscoverProbe probe, IPEndPoint from)
    {
        bool known = _store.FindByDeviceId(probe.DeviceId) is not null;
        bool pairing = IsPairingMode;
        if (!known && !(pairing && probe.Pairing)) return null;
        return new DiscoverAnnounce
        {
            DeviceId = _identity.DeviceId,
            DeviceName = _options.DeviceName,
            Port = TcpPort,
            Pairing = pairing,
        };
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException e)
            {
                _log.Warn($"Accept failed: {e.SocketErrorCode}");
                continue;
            }
            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient tcp)
    {
        var remote = tcp.Client.RemoteEndPoint as IPEndPoint;
        SslStream? ssl = null;
        bool handedOff = false;
        try
        {
            tcp.NoDelay = true;
            tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);

            using (var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                handshakeCts.CancelAfter(ProtocolConstants.HandshakeTimeout);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificateContext = _certificateContext,
                    ClientCertificateRequired = true,
                    // Chains are not validated: trust comes from the pinned fingerprint checked below.
                    RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    EnabledSslProtocols = _options.SslProtocols,
                }, handshakeCts.Token).ConfigureAwait(false);
            }

            var phoneCertificate = ssl.RemoteCertificate
                ?? throw new AuthenticationException("The phone did not send a certificate");
            byte[] fpPhone = Fingerprints.Of(phoneCertificate);

            Hello hello;
            using (var helloCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token))
            {
                helloCts.CancelAfter(ProtocolConstants.HandshakeTimeout);
                var first = await ReadEnvelopeAsync(ssl, helloCts.Token).ConfigureAwait(false);
                hello = first.Body as Hello ?? throw new ProtocolException($"Expected 'hello', got '{first.Type}'");
            }
            if (hello.Protocol > ProtocolConstants.Version)
            {
                await WriteAsync(ssl, new ErrorMessage(ErrorCodes.Unsupported, $"Protocol {hello.Protocol} is newer than this PC app supports")).ConfigureAwait(false);
                return;
            }

            var known = _store.FindByFingerprint(fpPhone);
            await WriteAsync(ssl, BuildHello(known is not null)).ConfigureAwait(false);

            PairedPhone phone;
            if (hello.Intent == Intents.Pair)
            {
                if (!IsPairingMode)
                {
                    _log.Info($"{hello.DeviceName} tried to pair, but pairing mode is off");
                    await WriteAsync(ssl, new ErrorMessage(ErrorCodes.NotInPairingMode, "Click \"Add phone\" in PhoneBridge on the PC first")).ConfigureAwait(false);
                    return;
                }
                if (Interlocked.Exchange(ref _pairingInProgress, 1) == 1)
                {
                    await WriteAsync(ssl, new ErrorMessage(ErrorCodes.PairingFailed, "Another phone is pairing right now")).ConfigureAwait(false);
                    return;
                }
                try
                {
                    var paired = await RunPairingAsync(ssl, hello, fpPhone, remote).ConfigureAwait(false);
                    if (paired is null) return;
                    phone = paired;
                }
                finally
                {
                    Interlocked.Exchange(ref _pairingInProgress, 0);
                }
            }
            else
            {
                if (known is null)
                {
                    _log.Info($"Rejected unpaired phone {hello.DeviceName} from {remote}");
                    await WriteAsync(ssl, new ErrorMessage(ErrorCodes.NotPaired, "This phone is not paired with this PC")).ConfigureAwait(false);
                    return;
                }
                phone = known with
                {
                    DeviceName = string.IsNullOrWhiteSpace(hello.DeviceName) ? known.DeviceName : hello.DeviceName,
                    Model = hello.Model ?? known.Model,
                    BluetoothName = hello.BluetoothName ?? known.BluetoothName,
                    LastAddress = remote?.Address.MapToIPv4().ToString(),
                    LastSeen = DateTimeOffset.Now,
                };
                _store.AddOrUpdate(phone);
            }

            var session = new PhoneSession(tcp, ssl, phone, hello, remote, _log);
            session.Closed += OnSessionClosed;
            lock (_sessions) _sessions.Add(session);
            handedOff = true;
            _log.Info($"Session {session.Id} started with {phone.DeviceName} ({remote})");
            try { SessionStarted?.Invoke(session); }
            catch (Exception e) { _log.Error("SessionStarted handler failed", e); }
            session.Start();
        }
        catch (Exception e) when (e is AuthenticationException or IOException or ProtocolException or OperationCanceledException or SocketException or FormatException)
        {
            _log.Warn($"Connection from {remote} ended during setup: {e.Message}");
        }
        catch (Exception e)
        {
            _log.Error($"Connection from {remote} failed", e);
        }
        finally
        {
            if (!handedOff)
            {
                ssl?.Dispose();
                tcp.Dispose();
            }
        }
    }

    private void OnSessionClosed(PhoneSession session, Exception? reason)
    {
        lock (_sessions) _sessions.Remove(session);
        try { SessionEnded?.Invoke(session); }
        catch (Exception e) { _log.Error("SessionEnded handler failed", e); }
    }

    private Hello BuildHello(bool paired) => new()
    {
        DeviceId = _identity.DeviceId,
        DeviceName = _options.DeviceName,
        Platform = Platforms.Windows,
        AppVersion = _options.AppVersion,
        OsVersion = _options.OsVersion,
        BluetoothAddress = SafeBluetoothAddress(),
        Paired = paired,
    };

    private string? SafeBluetoothAddress()
    {
        try { return _options.BluetoothAddressProvider?.Invoke(); }
        catch (Exception e)
        {
            _log.Debug($"Bluetooth address unavailable: {e.Message}");
            return null;
        }
    }

    private async Task<PairedPhone?> RunPairingAsync(SslStream ssl, Hello hello, byte[] fpPhone, IPEndPoint? remote)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        cts.CancelAfter(ProtocolConstants.PairingTimeout);
        PairingRequest? request = null;
        Task<Envelope>? phoneConfirm = null;
        try
        {
            var commitEnvelope = await ReadEnvelopeAsync(ssl, cts.Token).ConfigureAwait(false);
            var commit = commitEnvelope.Body as PairCommit ?? throw new ProtocolException($"Expected 'pair.commit', got '{commitEnvelope.Type}'");

            byte[] nonceB = PairingMath.NewNonce();
            await WriteAsync(ssl, new PairNonce(Convert.ToBase64String(nonceB))).ConfigureAwait(false);

            var revealEnvelope = await ReadEnvelopeAsync(ssl, cts.Token).ConfigureAwait(false);
            var reveal = revealEnvelope.Body as PairReveal ?? throw new ProtocolException($"Expected 'pair.reveal', got '{revealEnvelope.Type}'");
            byte[] nonceA = Convert.FromBase64String(reveal.Nonce);
            byte[] fpPc = _identity.Fingerprint;

            byte[] expected = PairingMath.Commitment(fpPhone, fpPc, nonceA);
            if (nonceA.Length != PairingMath.NonceSize || !Fingerprints.Equal(expected, Convert.FromBase64String(commit.Commitment)))
            {
                _log.Warn($"Pairing with {hello.DeviceName} failed: commitment mismatch");
                await WriteAsync(ssl, new ErrorMessage(ErrorCodes.PairingFailed, "Commitment mismatch")).ConfigureAwait(false);
                return null;
            }

            string code = PairingMath.Code(fpPhone, fpPc, nonceA, nonceB);
            request = new PairingRequest(hello.DeviceName, hello.Model, code);
            _log.Info($"Pairing with {hello.DeviceName}: code {request.FormattedCode}");

            // The phone's confirmation can arrive before or after the local user decides.
            phoneConfirm = ReadEnvelopeAsync(ssl, cts.Token);
            if (_options.AutoAcceptPairing)
            {
                request.Accept();
                PairingRequested?.Invoke(request); // observers still see the code
            }
            else if (PairingRequested is null) request.Reject();
            else PairingRequested.Invoke(request);

            bool phoneAccepted;
            bool localAccepted;
            var first = await Task.WhenAny(request.Decision, phoneConfirm).WaitAsync(cts.Token).ConfigureAwait(false);
            if (first == phoneConfirm)
            {
                phoneAccepted = (await phoneConfirm.ConfigureAwait(false)).Body is PairConfirm { Accepted: true };
                if (!phoneAccepted)
                {
                    request.Cancel("Pairing was cancelled on the phone");
                    return null;
                }
                localAccepted = await request.Decision.WaitAsync(cts.Token).ConfigureAwait(false);
                await WriteAsync(ssl, new PairConfirm(localAccepted)).ConfigureAwait(false);
            }
            else
            {
                localAccepted = await request.Decision.ConfigureAwait(false);
                await WriteAsync(ssl, new PairConfirm(localAccepted)).ConfigureAwait(false);
                if (!localAccepted) return null;
                phoneAccepted = (await phoneConfirm.WaitAsync(cts.Token).ConfigureAwait(false)).Body is PairConfirm { Accepted: true };
                if (!phoneAccepted)
                {
                    request.Cancel("Pairing was cancelled on the phone");
                    return null;
                }
            }
            if (!localAccepted) return null;

            var phone = new PairedPhone
            {
                DeviceId = hello.DeviceId,
                DeviceName = hello.DeviceName,
                Fingerprint = Fingerprints.ToBase64(fpPhone),
                Model = hello.Model,
                BluetoothName = hello.BluetoothName,
                LastAddress = remote?.Address.MapToIPv4().ToString(),
                PairedAt = DateTimeOffset.Now,
                LastSeen = DateTimeOffset.Now,
            };
            _store.AddOrUpdate(phone);
            StopPairingMode();
            _log.Info($"Paired with {phone.DeviceName}");
            request.Complete();
            try { PhonePaired?.Invoke(phone); }
            catch (Exception e) { _log.Error("PhonePaired handler failed", e); }
            return phone;
        }
        catch (Exception e)
        {
            request?.Cancel(e is OperationCanceledException ? "Pairing timed out" : "The phone disconnected");
            throw;
        }
        finally
        {
            // Observe the pending read if we bailed out early so it does not surface as unobserved.
            _ = phoneConfirm?.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private static async Task<Envelope> ReadEnvelopeAsync(Stream stream, CancellationToken ct)
    {
        while (true)
        {
            var frame = await FrameCodec.ReadAsync(stream, ct).ConfigureAwait(false)
                ?? throw new EndOfStreamException("The phone closed the connection");
            if (frame.Kind != ProtocolConstants.FrameKindJson) continue;
            var envelope = MessageSerializer.Deserialize(frame.Payload);
            if (envelope.Body is ErrorMessage error)
                throw new ProtocolException($"Phone reported '{error.Code}': {error.Message}");
            return envelope;
        }
    }

    private static Task WriteAsync(Stream stream, IMessage message) =>
        FrameCodec.WriteAsync(stream, ProtocolConstants.FrameKindJson, MessageSerializer.Serialize(message));

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _pairingTimer?.Dispose();
        _discovery?.Dispose();
        try { _listener?.Stop(); } catch (SocketException) { }
        foreach (var session in Sessions) await session.CloseAsync().ConfigureAwait(false);
    }
}
