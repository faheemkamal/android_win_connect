using PhoneBridge.App.Infrastructure;
using PhoneBridge.Core.Util;
using Windows.ApplicationModel.Calls;
using Windows.Devices.Enumeration;
using Windows.Foundation.Metadata;

namespace PhoneBridge.App.Services;

public enum HfpState
{
    /// <summary>Not installed as an MSIX package, so Windows does not allow the hands-free role.</summary>
    Unavailable,
    /// <summary>No phone chosen yet.</summary>
    NotConfigured,
    /// <summary>The chosen phone is not paired over Bluetooth (or Bluetooth is off).</summary>
    NotFound,
    Connecting,
    Connected,
    /// <summary>Registered, but the phone is out of range or its Bluetooth is off.</summary>
    Disconnected,
    AccessDenied,
    Error,
}

public sealed record HfpDevice(string Id, string Name, string? Address);

/// <summary>A call as Windows sees it on the Bluetooth phone line.</summary>
public sealed record HfpCall(string CallId, string? Number, string? Name, bool Incoming, PhoneCallStatus Status);

/// <summary>
/// Call audio through the PC: claims the Bluetooth Hands-Free (HF) role for a paired phone with
/// <see cref="PhoneLineTransportDevice"/> so Windows routes call audio to the PC's speakers and
/// microphone, like a car kit. On Windows 11 it also uses <see cref="PhoneCall"/> for answer, end,
/// mute, hold, keypad tones and moving the audio back to the phone.
///
/// Needs MSIX package identity with the phoneLineTransportManagement capability (see
/// windows/packaging/AppxManifest.xml). Sideloaded packages need no Microsoft approval.
/// </summary>
public sealed class HfpService : ObservableObject, IDisposable
{
    private const string AddressProperty = "System.DeviceInterface.Bluetooth.DeviceAddress";
    private readonly ILog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly System.Windows.Threading.DispatcherTimer _reconcile;
    private PhoneLineTransportDevice? _device;
    private PhoneLineWatcher? _watcher;
    private PhoneLine? _line;
    private HfpState _state = HfpState.NotConfigured;
    private string _statusText = "";
    private string? _deviceName;
    private string? _deviceId;

    public HfpService(ILog log)
    {
        _log = log;
        _reconcile = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _reconcile.Tick += async (_, _) => await ReconcileAsync();
        if (!PackageInfo.HasIdentity)
        {
            SetState(HfpState.Unavailable, "Calling through the PC needs the installed (MSIX) version of PhoneBridge.");
        }
        else
        {
            SetState(HfpState.NotConfigured, "Choose your phone below.");
        }
    }

    public HfpState State { get => _state; private set => Set(ref _state, value); }
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string? DeviceName { get => _deviceName; private set => Set(ref _deviceName, value); }
    public string? DeviceId => _deviceId;

    public bool IsConnected => State == HfpState.Connected;

    /// <summary>The phone plays its own ringtone through the PC, so a local ringtone would double it.</summary>
    public bool InBandRinging
    {
        get
        {
            try { return IsConnected && CallControlSupported && _device?.InBandRingingEnabled == true; }
            catch { return false; }
        }
    }
    public bool CanDial => _line?.CanDial == true;

    /// <summary>Windows 11 call control (answer, hold, keypad, audio switch) is available.</summary>
    public static bool CallControlSupported { get; } = ApiInformation.IsTypePresent("Windows.ApplicationModel.Calls.PhoneCall");

    public event Action? CallsMayHaveChanged;

    /// <summary>Phones paired with this PC over Bluetooth that offer a phone line.</summary>
    public async Task<IReadOnlyList<HfpDevice>> ListDevicesAsync()
    {
        try
        {
            string selector = PhoneLineTransportDevice.GetDeviceSelector(PhoneLineTransport.Bluetooth);
            var devices = await DeviceInformation.FindAllAsync(selector, [AddressProperty]);
            return devices.Select(d => new HfpDevice(d.Id, d.Name,
                d.Properties.TryGetValue(AddressProperty, out var a) ? a as string : null)).ToList();
        }
        catch (Exception e)
        {
            _log.Warn("Could not list Bluetooth phones", e);
            return [];
        }
    }

    /// <summary>Uses the saved phone, or picks one by Bluetooth name, or the only one there is.</summary>
    public async Task<HfpDevice?> AutoSelectAsync(string? savedId, string? phoneBluetoothName)
    {
        if (State == HfpState.Unavailable) return null;
        var devices = await ListDevicesAsync();
        var chosen = devices.FirstOrDefault(d => d.Id == savedId)
            ?? (phoneBluetoothName is null ? null : devices.FirstOrDefault(d => string.Equals(d.Name, phoneBluetoothName, StringComparison.OrdinalIgnoreCase)))
            ?? (devices.Count == 1 ? devices[0] : null);
        if (chosen is null)
        {
            if (devices.Count == 0) SetState(HfpState.NotFound, "Pair your phone with this PC in Windows Bluetooth settings first.");
            else SetState(HfpState.NotConfigured, "Choose your phone below.");
            return null;
        }
        await ConnectAsync(chosen.Id, chosen.Name);
        return chosen;
    }

    public async Task ConnectAsync(string deviceId, string? name)
    {
        if (State == HfpState.Unavailable) return;
        await _gate.WaitAsync();
        try
        {
            if (_deviceId == deviceId && State == HfpState.Connected) return;
            DetachLocked(unregister: false);
            _deviceId = deviceId;
            DeviceName = name;
            SetState(HfpState.Connecting, $"Connecting to {name ?? "your phone"} over Bluetooth…");

            _device = PhoneLineTransportDevice.FromId(deviceId);
            if (_device is null)
            {
                SetState(HfpState.NotFound, "That phone is no longer paired over Bluetooth.");
                return;
            }

            var access = await _device.RequestAccessAsync();
            _log.Info($"HFP: access {access}");
            if (access != DeviceAccessStatus.Allowed)
            {
                SetState(HfpState.AccessDenied, $"Windows denied access to the phone line ({access}). Check Settings → Privacy & security → Phone calls.");
                return;
            }

            if (!_device.IsRegistered())
            {
                _log.Info("HFP: registering for the hands-free role");
                _device.RegisterApp();
                if (!_device.IsRegistered())
                {
                    SetState(HfpState.Error, "Windows did not grant the hands-free role. If Phone Link is set up for calls, turn calls off there and try again.");
                    return;
                }
            }

            if (CallControlSupported)
            {
                _device.AudioRoutingStatusChanged += (d, _) => _log.Info($"HFP: audio routing {d.AudioRoutingStatus}");
            }

            bool connected = await _device.ConnectAsync();
            _log.Info($"HFP: connect returned {connected}");
            await WatchLinesAsync();
            if (connected || CanDial)
            {
                SetState(HfpState.Connected, $"Connected to {name ?? "your phone"}. Call audio plays on this PC.");
            }
            else
            {
                SetState(HfpState.Disconnected, $"{name ?? "The phone"} is registered but not connected. Make sure its Bluetooth is on and it is nearby; PhoneBridge retries every 30 seconds.");
            }
            _reconcile.Start();
        }
        catch (UnauthorizedAccessException e)
        {
            _log.Warn("HFP: access denied", e);
            SetState(HfpState.AccessDenied, "Windows refused the hands-free role. If Phone Link uses this phone for calls, turn that off (Phone Link → Settings → Features → Calls) or remove the phone there, then reconnect.");
        }
        catch (Exception e)
        {
            _log.Error("HFP: connect failed", e);
            SetState(HfpState.Error, $"Bluetooth calling failed: {e.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops using the phone for call audio and releases the hands-free role.</summary>
    public async Task ForgetAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _reconcile.Stop();
            DetachLocked(unregister: true);
            _deviceId = null;
            DeviceName = null;
            if (State != HfpState.Unavailable) SetState(HfpState.NotConfigured, "Choose your phone below.");
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReconcileAsync()
    {
        if (_deviceId is null || State is HfpState.Unavailable or HfpState.Connecting) return;
        if (State == HfpState.Connected && _device is not null)
        {
            try
            {
                if (_device.IsRegistered()) return;
                _log.Warn("HFP: the hands-free role was lost; claiming it again");
            }
            catch (Exception e)
            {
                _log.Warn("HFP: could not check registration", e);
                return;
            }
        }
        await ConnectAsync(_deviceId, DeviceName);
    }

    private async Task WatchLinesAsync()
    {
        var store = await PhoneCallManager.RequestStoreAsync();
        _watcher = store.RequestLineWatcher();
        _watcher.LineAdded += async (_, e) => await ConsiderLineAsync(e.LineId);
        _watcher.LineUpdated += async (_, e) => await ConsiderLineAsync(e.LineId);
        _watcher.LineRemoved += (_, e) =>
        {
            if (_line?.Id == e.LineId)
            {
                _line = null;
                Ui.Post(() => CallsMayHaveChanged?.Invoke());
            }
        };
        _watcher.Start();
    }

    private async Task ConsiderLineAsync(Guid lineId)
    {
        try
        {
            var line = await PhoneLine.FromIdAsync(lineId);
            if (line.Transport != PhoneLineTransport.Bluetooth || _device is null) return;
            if (ApiInformation.IsPropertyPresent("Windows.ApplicationModel.Calls.PhoneLine", "TransportDeviceId")
                && !string.Equals(line.TransportDeviceId, _device.DeviceId, StringComparison.OrdinalIgnoreCase))
                return;
            bool isNew = _line?.Id != line.Id;
            _line = line;
            if (isNew)
            {
                _log.Info($"HFP: phone line ready (can dial: {line.CanDial})");
                line.LineChanged += (_, _) => Ui.Post(() => CallsMayHaveChanged?.Invoke());
            }
            Ui.Post(() =>
            {
                if (line.CanDial && State != HfpState.Connected)
                    SetState(HfpState.Connected, $"Connected to {DeviceName ?? "your phone"}. Call audio plays on this PC.");
                CallsMayHaveChanged?.Invoke();
            });
        }
        catch (Exception e)
        {
            _log.Warn("HFP: phone line lookup failed", e);
        }
    }

    // ------------------------------------------------------------------ calls

    public bool Dial(string number, string? displayName)
    {
        var line = _line;
        if (line is null || !line.CanDial) return false;
        try
        {
            line.Dial(number, displayName ?? number);
            _log.Info($"HFP: dialing {number}");
            return true;
        }
        catch (Exception e)
        {
            _log.Warn("HFP: dial failed", e);
            return false;
        }
    }

    public async Task<IReadOnlyList<HfpCall>> GetCallsAsync()
    {
        var line = _line;
        if (!CallControlSupported || line is null) return [];
        try
        {
            var result = await line.GetAllActivePhoneCallsAsync();
            var calls = new List<HfpCall>();
            foreach (var call in result.AllActivePhoneCalls)
            {
                var info = call.GetPhoneCallInfo();
                calls.Add(new HfpCall(call.CallId, info?.PhoneNumber, info?.DisplayName, info?.CallDirection == PhoneCallDirection.Incoming, call.Status));
            }
            return calls;
        }
        catch (Exception e)
        {
            _log.Debug($"HFP: listing calls failed: {e.Message}");
            return [];
        }
    }

    private async Task<bool> OnCallsAsync(Func<PhoneCall, bool> action)
    {
        var line = _line;
        if (!CallControlSupported || line is null) return false;
        try
        {
            var result = await line.GetAllActivePhoneCallsAsync();
            foreach (var call in result.AllActivePhoneCalls)
            {
                if (action(call)) return true;
            }
        }
        catch (Exception e)
        {
            _log.Warn("HFP: call action failed", e);
        }
        return false;
    }

    private static bool Ok(PhoneCallOperationStatus status) => status == PhoneCallOperationStatus.Succeeded;

    public Task<bool> AcceptAsync() => OnCallsAsync(c => c.Status == PhoneCallStatus.Incoming && Ok(c.AcceptIncoming()));
    public Task<bool> RejectAsync() => OnCallsAsync(c => c.Status == PhoneCallStatus.Incoming && Ok(c.RejectIncoming()));
    public Task<bool> EndAsync() => OnCallsAsync(c => c.Status != PhoneCallStatus.Ended && Ok(c.End()));
    public Task<bool> SetMuteAsync(bool muted) => OnCallsAsync(c => Ok(muted ? c.Mute() : c.Unmute()));
    public Task<bool> SetHoldAsync(bool hold) => OnCallsAsync(c => Ok(hold ? c.Hold() : c.ResumeFromHold()));

    /// <summary>Moves the call audio to the phone (true) or back to this PC (false).</summary>
    public Task<bool> SetAudioOnPhoneAsync(bool onPhone) =>
        OnCallsAsync(c => Ok(c.ChangeAudioDevice(onPhone ? PhoneCallAudioDevice.LocalDevice : PhoneCallAudioDevice.RemoteDevice)));

    public Task<bool> SendDtmfAsync(char digit)
    {
        DtmfKey? key = digit switch
        {
            >= '0' and <= '9' => (DtmfKey)(digit - '0'),
            '*' => DtmfKey.Star,
            '#' => DtmfKey.Pound,
            _ => null,
        };
        return key is null
            ? Task.FromResult(false)
            : OnCallsAsync(c => c.Status == PhoneCallStatus.Talking && Ok(c.SendDtmfKey(key.Value, DtmfToneAudioPlayback.Play)));
    }

    // ------------------------------------------------------------------ helpers

    private void DetachLocked(bool unregister)
    {
        try { _watcher?.Stop(); } catch { /* already stopped */ }
        _watcher = null;
        _line = null;
        if (unregister && _device is not null)
        {
            try
            {
                if (_device.IsRegistered()) _device.UnregisterApp();
            }
            catch (Exception e)
            {
                _log.Warn("HFP: unregister failed", e);
            }
        }
        _device = null;
    }

    private void SetState(HfpState state, string text)
    {
        Ui.Post(() =>
        {
            State = state;
            StatusText = text;
            Raise(nameof(IsConnected));
            Raise(nameof(CanDial));
        });
        _log.Info($"HFP: {state} - {text}");
    }

    public void Dispose()
    {
        _reconcile.Stop();
        DetachLocked(unregister: false);
    }
}
