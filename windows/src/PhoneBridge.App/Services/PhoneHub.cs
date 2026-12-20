using PhoneBridge.App.Infrastructure;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.Services;

/// <summary>
/// The app's view of the phone: owns the <see cref="BridgeServer"/>, tracks the active session and
/// turns protocol messages into UI-thread events. All public members are used from the UI thread.
/// </summary>
public sealed class PhoneHub : ObservableObject, IAsyncDisposable
{
    private readonly ILog _log;
    private PhoneSession? _session;
    private DeviceStatus? _status;
    private IReadOnlyList<CallInfo> _calls = [];
    private bool _pairingMode;

    public PhoneHub(DeviceIdentity identity, ILog log, string? bluetoothAddress)
    {
        _log = log;
        Store = new JsonFilePairedPhoneStore(AppPaths.PairedPhones);
        Server = new BridgeServer(identity, Store, new BridgeServerOptions
        {
            AppVersion = PackageInfo.Version,
            OsVersion = Environment.OSVersion.Version.ToString(),
            BluetoothAddressProvider = () => BluetoothAddress,
        }, log);
        BluetoothAddress = bluetoothAddress;
        PairedPhones = new ObservableCollection<PairedPhone>(Store.All);
        Store.Changed += () => Ui.Post(() =>
        {
            PairedPhones.Clear();
            foreach (var p in Store.All.OrderByDescending(p => p.LastSeen ?? p.PairedAt)) PairedPhones.Add(p);
        });
        Server.SessionStarted += OnSessionStarted;
        Server.PairingRequested += r => Ui.Post(() => PairingRequested?.Invoke(r));
        Server.PhonePaired += p => Ui.Post(() => PhonePaired?.Invoke(p));
        Server.PairingModeChanged += on => Ui.Post(() => IsPairingMode = on);
    }

    public BridgeServer Server { get; }
    public JsonFilePairedPhoneStore Store { get; }
    public ObservableCollection<PairedPhone> PairedPhones { get; }
    public string? BluetoothAddress { get; set; }

    public PhoneSession? Session => _session;
    public bool IsConnected => _session is not null;
    public string? PhoneName => _session?.Phone.DeviceName;
    public string? PhoneModel => _session?.Hello.Model;
    public string? PhoneBluetoothName => _session?.Hello.BluetoothName;
    public string? PhoneDeviceId => _session?.Phone.DeviceId;
    public DeviceStatus? Status { get => _status; private set { Set(ref _status, value); Raise(nameof(BatteryText)); } }
    public IReadOnlyList<CallInfo> Calls { get => _calls; private set => Set(ref _calls, value); }
    public bool IsPairingMode { get => _pairingMode; private set => Set(ref _pairingMode, value); }

    public string BatteryText => _status?.Battery is int b ? $"{b}%{(_status.Charging == true ? " ⚡" : "")}" : "";

    public event Action<PhoneSession>? Connected;
    public event Action? Disconnected;
    public event Action<IReadOnlyList<CallInfo>>? CallsChanged;
    public event Action<CallEnded>? CallFinished;
    public event Action<SmsReceived>? SmsArrived;
    public event Action<long?>? SmsUpdated;
    public event Action? CallLogUpdated;
    public event Action<PhoneNotification>? NotificationPosted;
    public event Action<string>? NotificationRemoved;
    public event Action<PairingRequest>? PairingRequested;
    public event Action<PairedPhone>? PhonePaired;

    public void Start() => Server.Start();

    public void StartPairing() => Server.StartPairingMode(TimeSpan.FromMinutes(5));
    public void StopPairing() => Server.StopPairingMode();
    public Task UnpairAsync(string deviceId) => Server.UnpairAsync(deviceId);

    public async Task<T> RequestAsync<T>(IMessage message, TimeSpan? timeout = null) where T : class, IMessage
    {
        var session = _session ?? throw new InvalidOperationException("Your phone is not connected.");
        return await session.RequestAsync<T>(message, timeout);
    }

    public async Task SendAsync(IMessage message)
    {
        var session = _session ?? throw new InvalidOperationException("Your phone is not connected.");
        await session.SendAsync(message);
    }

    private void OnSessionStarted(PhoneSession session)
    {
        session.MessageReceived += (s, e) => Ui.Post(() => OnMessage(s, e));
        session.Closed += (s, _) => Ui.Post(() => OnClosed(s));
        Ui.Post(() =>
        {
            var previous = _session;
            _session = session;
            // The phone reconnected before the old connection timed out: keep only the new one.
            if (previous is not null && previous != session && previous.Phone.DeviceId == session.Phone.DeviceId)
                _ = previous.CloseAsync();
            RaiseSessionProperties();
            _log.Info($"Phone connected: {session.Phone.DeviceName}");
            Connected?.Invoke(session);
        });
    }

    private void OnClosed(PhoneSession session)
    {
        if (_session != session) return;
        _session = Server.Sessions.LastOrDefault(s => !s.IsClosed);
        if (_session is null)
        {
            Status = null;
            if (Calls.Count > 0)
            {
                Calls = [];
                CallsChanged?.Invoke(Calls);
            }
        }
        RaiseSessionProperties();
        if (_session is null) Disconnected?.Invoke();
        else Connected?.Invoke(_session);
    }

    private void OnMessage(PhoneSession session, Envelope envelope)
    {
        if (session != _session) return;
        switch (envelope.Body)
        {
            case CallStateMessage state:
                Calls = state.Calls;
                CallsChanged?.Invoke(state.Calls);
                break;
            case CallEnded ended:
                CallFinished?.Invoke(ended);
                break;
            case DeviceStatus status:
                Status = status;
                break;
            case SmsReceived sms:
                SmsArrived?.Invoke(sms);
                break;
            case SmsChanged changed:
                SmsUpdated?.Invoke(changed.ThreadId);
                break;
            case CallLogChanged:
                CallLogUpdated?.Invoke();
                break;
            case NotifPosted posted:
                NotificationPosted?.Invoke(posted.Notification);
                break;
            case NotifRemoved removed:
                NotificationRemoved?.Invoke(removed.Key);
                break;
            case Unpair:
                Store.Remove(session.Phone.DeviceId);
                _ = session.CloseAsync();
                break;
            default:
                if (envelope.Id is int id)
                    _ = session.ReplyAsync(id, new ErrorMessage(ErrorCodes.Unsupported, $"The PC does not handle '{envelope.Type}'"));
                break;
        }
    }

    private void RaiseSessionProperties()
    {
        Raise(nameof(Session));
        Raise(nameof(IsConnected));
        Raise(nameof(PhoneName));
        Raise(nameof(PhoneModel));
        Raise(nameof(PhoneBluetoothName));
        Raise(nameof(PhoneDeviceId));
    }

    public async ValueTask DisposeAsync() => await Server.DisposeAsync();
}
