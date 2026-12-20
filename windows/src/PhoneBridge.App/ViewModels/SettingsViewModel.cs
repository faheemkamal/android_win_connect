using System.Diagnostics;
using System.Windows.Input;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Services;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.ViewModels;

/// <summary>Pairing, Bluetooth calling setup and preferences.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly PhoneHub _hub;
    private readonly AppSettings _settings;
    private readonly ILog _log;
    private PairingRequest? _request;
    private string _pairingStatus = "";
    private HfpDevice? _selectedDevice;
    private bool _startWithWindows;

    public SettingsViewModel(PhoneHub hub, HfpService hfp, AppSettings settings, ILog log)
    {
        _hub = hub;
        Hfp = hfp;
        _settings = settings;
        _log = log;

        AddPhoneCommand = new RelayCommand(StartPairing);
        CancelPairingCommand = new RelayCommand(StopPairing);
        AcceptPairingCommand = new RelayCommand(() => _request?.Accept(), () => _request is not null);
        RejectPairingCommand = new RelayCommand(() => { _request?.Reject(); Request = null; PairingStatus = "Pairing declined."; }, () => _request is not null);
        RemovePhoneCommand = new AsyncCommand(async p => { if (p is PairedPhone phone) await _hub.UnpairAsync(phone.DeviceId); });
        RefreshDevicesCommand = new AsyncCommand(LoadDevicesAsync);
        ConnectHfpCommand = new AsyncCommand(ConnectHfpAsync, () => SelectedDevice is not null && Hfp.State != HfpState.Unavailable);
        ForgetHfpCommand = new AsyncCommand(ForgetHfpAsync, () => Hfp.DeviceId is not null);
        OpenBluetoothSettingsCommand = new RelayCommand(() => Open("ms-settings:bluetooth"));
        OpenLogsCommand = new RelayCommand(() => Open(AppPaths.Logs));
        ClearMutedAppsCommand = new RelayCommand(() => { _settings.MutedApps.Clear(); _settings.Save(); Raise(nameof(MutedAppsText)); });

        hub.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PhoneHub.IsPairingMode))
            {
                Raise(nameof(IsPairing));
                if (!hub.IsPairingMode && _request is null && PairingStatus.StartsWith("Waiting")) PairingStatus = "";
            }
            if (e.PropertyName == nameof(PhoneHub.IsConnected)) Raise(nameof(ConnectedPhoneId));
        };
        _ = LoadStartupStateAsync();
    }

    public HfpService Hfp { get; }
    public ObservableCollection<PairedPhone> PairedPhones => _hub.PairedPhones;
    public ObservableCollection<HfpDevice> HfpDevices { get; } = [];

    public ICommand AddPhoneCommand { get; }
    public ICommand CancelPairingCommand { get; }
    public ICommand AcceptPairingCommand { get; }
    public ICommand RejectPairingCommand { get; }
    public ICommand RemovePhoneCommand { get; }
    public ICommand RefreshDevicesCommand { get; }
    public ICommand ConnectHfpCommand { get; }
    public ICommand ForgetHfpCommand { get; }
    public ICommand OpenBluetoothSettingsCommand { get; }
    public ICommand OpenLogsCommand { get; }
    public ICommand ClearMutedAppsCommand { get; }

    // ------------------------------------------------------------------ pairing

    public bool IsPairing => _hub.IsPairingMode || _request is not null;
    public string? ConnectedPhoneId => _hub.PhoneDeviceId;
    public string PcName => Environment.MachineName;
    public string PcAddresses => string.Join("   ", SystemInfo.LocalAddresses());
    public int Port => _hub.Server.TcpPort;

    public PairingRequest? Request
    {
        get => _request;
        private set
        {
            Set(ref _request, value);
            Raise(nameof(PairingCode));
            Raise(nameof(HasRequest));
            Raise(nameof(IsPairing));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasRequest => _request is not null;
    public string? PairingCode => _request?.FormattedCode;
    public string PairingStatus { get => _pairingStatus; private set => Set(ref _pairingStatus, value); }

    public void StartPairing()
    {
        _hub.StartPairing();
        Request = null;
        PairingStatus = "Waiting for your phone… On the phone, open PhoneBridge and tap \"Pair with PC\".";
        Raise(nameof(PcAddresses));
        Raise(nameof(IsPairing));
    }

    private void StopPairing()
    {
        _request?.Reject();
        Request = null;
        _hub.StopPairing();
        PairingStatus = "";
        Raise(nameof(IsPairing));
    }

    public void OnPairingRequested(PairingRequest request)
    {
        Request = request;
        PairingStatus = $"{request.PhoneName} wants to pair. Check that the phone shows the same code, then click Pair.";
        request.Cancelled += reason => Ui.Post(() =>
        {
            if (Request != request) return;
            Request = null;
            PairingStatus = reason;
        });
        request.Completed += () => Ui.Post(() =>
        {
            if (Request != request) return;
            Request = null;
            PairingStatus = $"Paired with {request.PhoneName}.";
            Raise(nameof(IsPairing));
        });
    }

    // ------------------------------------------------------------------ bluetooth calling

    public HfpDevice? SelectedDevice
    {
        get => _selectedDevice;
        set { Set(ref _selectedDevice, value); CommandManager.InvalidateRequerySuggested(); }
    }

    public bool CallControlSupported => HfpService.CallControlSupported;

    public async Task LoadDevicesAsync()
    {
        var devices = await Hfp.ListDevicesAsync();
        HfpDevices.Clear();
        foreach (var d in devices) HfpDevices.Add(d);
        SelectedDevice = HfpDevices.FirstOrDefault(d => d.Id == (Hfp.DeviceId ?? _settings.HfpDeviceId))
            ?? HfpDevices.FirstOrDefault(d => string.Equals(d.Name, _hub.PhoneBluetoothName, StringComparison.OrdinalIgnoreCase))
            ?? (HfpDevices.Count == 1 ? HfpDevices[0] : null);
    }

    private async Task ConnectHfpAsync()
    {
        if (SelectedDevice is not { } device) return;
        _settings.HfpDeviceId = device.Id;
        _settings.HfpDeviceName = device.Name;
        _settings.HfpEnabled = true;
        _settings.Save();
        await Hfp.ConnectAsync(device.Id, device.Name);
    }

    private async Task ForgetHfpAsync()
    {
        _settings.HfpDeviceId = null;
        _settings.HfpDeviceName = null;
        _settings.HfpEnabled = false;
        _settings.Save();
        await Hfp.ForgetAsync();
    }

    // ------------------------------------------------------------------ preferences

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (!Set(ref _startWithWindows, value)) return;
            _ = ApplyStartupAsync(value);
        }
    }

    public bool ShowCallWindow { get => _settings.ShowCallWindow; set { _settings.ShowCallWindow = value; Save(); } }
    public bool RingOnPc { get => _settings.RingOnPc; set { _settings.RingOnPc = value; Save(); } }
    public bool SmsToasts { get => _settings.SmsToasts; set { _settings.SmsToasts = value; Save(); } }
    public bool NotificationToasts { get => _settings.NotificationToasts; set { _settings.NotificationToasts = value; Save(); } }
    public bool CallToasts { get => _settings.CallToasts; set { _settings.CallToasts = value; Save(); } }

    public string MutedAppsText => _settings.MutedApps.Count == 0 ? "None" : string.Join(", ", _settings.MutedApps);

    public string Version => PackageInfo.Version + (PackageInfo.HasIdentity ? "" : " (not installed as a package)");
    public string DataFolder => AppPaths.Data;

    private void Save([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        _settings.Save();
        Raise(name);
    }

    private async Task LoadStartupStateAsync()
    {
        try
        {
            _startWithWindows = await StartupRegistration.IsEnabledAsync();
            Raise(nameof(StartWithWindows));
        }
        catch (Exception e)
        {
            _log.Warn("Could not read the startup setting", e);
        }
    }

    private async Task ApplyStartupAsync(bool enabled)
    {
        try
        {
            bool actual = await StartupRegistration.SetEnabledAsync(enabled);
            if (actual != enabled)
            {
                _startWithWindows = actual;
                Raise(nameof(StartWithWindows));
                Ui.ReportError(new InvalidOperationException("Windows did not allow PhoneBridge to start automatically. Check Settings → Apps → Startup."));
            }
        }
        catch (Exception e)
        {
            _log.Warn("Could not change the startup setting", e);
        }
    }

    private static void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Ui.ReportError(e);
        }
    }
}
