using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Views;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Util;
using Windows.ApplicationModel.Calls;

namespace PhoneBridge.App.Services;

/// <summary>
/// Everything about calls on the PC: the incoming-call window, ringing, missed-call toasts and the
/// call buttons. Each action takes the most reliable path available:
/// <list type="bullet">
/// <item>answer / decline / hang up: the phone over Wi-Fi first, Windows' Bluetooth call control as fallback</item>
/// <item>dial: Windows' Bluetooth line first (audio is then sure to be on the PC), the phone as fallback</item>
/// <item>mute / hold / keypad / audio switch: Windows' Bluetooth call control (Windows 11)</item>
/// </list>
/// It is also the DataContext of <see cref="CallWindow"/>.
/// </summary>
public sealed class CallManager : ObservableObject
{
    private readonly PhoneHub _hub;
    private readonly HfpService _hfp;
    private readonly AppSettings _settings;
    private readonly ToastService _toasts;
    private readonly ILog _log;
    private readonly Ringer _ringer = new();
    private readonly DispatcherTimer _tick;
    private readonly HashSet<string> _declinedOnPc = [];
    private CallWindow? _window;
    private CallInfo? _current;
    private bool _ended;
    private bool _muted;
    private bool _onHold;
    private bool _audioOnPhone;
    private bool _showKeypad;
    private (string Number, string? Name, DateTime At)? _lastDialed;
    private ImageSource? _photo;
    private string? _photoSource;
    private int _hfpPollCounter;

    public CallManager(PhoneHub hub, HfpService hfp, AppSettings settings, ToastService toasts, ILog log)
    {
        _hub = hub;
        _hfp = hfp;
        _settings = settings;
        _toasts = toasts;
        _log = log;
        _hub.CallsChanged += OnPhoneCallsChanged;
        _hub.CallFinished += OnCallEnded;
        _hfp.CallsMayHaveChanged += () => _hfpPollCounter = 0;
        _hfp.PropertyChanged += (_, _) => RaiseAll();
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += async (_, _) => await OnTickAsync();
        _tick.Start();

        AnswerCommand = new AsyncCommand(AnswerAsync);
        DeclineCommand = new AsyncCommand(DeclineAsync);
        HangUpCommand = new AsyncCommand(HangUpAsync);
        MuteCommand = new AsyncCommand(ToggleMuteAsync);
        HoldCommand = new AsyncCommand(ToggleHoldAsync, () => CanControlInCall);
        AudioCommand = new AsyncCommand(ToggleAudioAsync, () => CanControlInCall);
        KeypadCommand = new RelayCommand(() => ShowKeypad = !ShowKeypad, () => CanControlInCall);
        DtmfCommand = new AsyncCommand(p => SendDtmfAsync(p as string));
        CloseWindowCommand = new RelayCommand(HideWindow);
    }

    public ICommand AnswerCommand { get; }
    public ICommand DeclineCommand { get; }
    public ICommand HangUpCommand { get; }
    public ICommand MuteCommand { get; }
    public ICommand HoldCommand { get; }
    public ICommand AudioCommand { get; }
    public ICommand KeypadCommand { get; }
    public ICommand DtmfCommand { get; }
    public ICommand CloseWindowCommand { get; }

    public CallInfo? Current => _current;
    public bool HasCall => _current is not null && !_ended;
    public bool IsIncomingRinging => _current is { State: CallStates.Ringing, Direction: CallDirections.Incoming } && !_ended;
    public bool IsInCall => _current is { State: CallStates.Active or CallStates.Holding or CallStates.Dialing } && !_ended;
    public bool IsEnded => _ended;

    public string DisplayName => _current?.Name ?? FormatNumber(_current?.Number) ?? "Unknown caller";
    public string? DisplayNumber => _current?.Name is null ? null : FormatNumber(_current.Number);

    public string Initials
    {
        get
        {
            var name = _current?.Name;
            if (string.IsNullOrWhiteSpace(name)) return "#";
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Concat(parts.Take(2).Select(p => char.ToUpperInvariant(p[0])));
        }
    }

    public ImageSource? Photo
    {
        get
        {
            var source = _current?.Photo;
            if (source == _photoSource) return _photo;
            _photoSource = source;
            _photo = DecodeImage(source);
            return _photo;
        }
    }

    public bool HasPhoto => Photo is not null;

    public string StatusText
    {
        get
        {
            if (_ended) return "Call ended";
            return _current?.State switch
            {
                CallStates.Ringing => "Incoming call",
                CallStates.Dialing => "Calling…",
                CallStates.Holding => "On hold",
                CallStates.Active when _onHold => "On hold",
                CallStates.Active => Duration(),
                _ => "",
            };
        }
    }

    public bool Muted { get => _muted; private set { Set(ref _muted, value); Raise(nameof(MuteLabel)); } }
    public bool OnHold { get => _onHold; private set { Set(ref _onHold, value); Raise(nameof(HoldLabel)); Raise(nameof(StatusText)); } }
    public bool AudioOnPhone { get => _audioOnPhone; private set { Set(ref _audioOnPhone, value); Raise(nameof(AudioLabel)); Raise(nameof(AudioRouteText)); } }
    public bool ShowKeypad { get => _showKeypad; set => Set(ref _showKeypad, value); }

    public string MuteLabel => Muted ? "Unmute" : "Mute";
    public string HoldLabel => OnHold ? "Resume" : "Hold";
    public string AudioLabel => AudioOnPhone ? "Use PC" : "Use phone";

    /// <summary>Windows' Bluetooth call control is available for hold, keypad and audio switching.</summary>
    public bool CanControlInCall => _hfp.IsConnected && HfpService.CallControlSupported;

    public string AudioRouteText =>
        !_hfp.IsConnected ? "Talk on your phone (Bluetooth calling is not connected)"
        : AudioOnPhone ? "Audio is on your phone"
        : "Audio is on this PC";

    // ------------------------------------------------------------------ actions

    public async Task DialAsync(string number, string? name = null)
    {
        number = CleanNumber(number);
        if (number.Length == 0) return;
        _lastDialed = (number, name, DateTime.Now);
        if (_hfp.CanDial && _hfp.Dial(number, name))
        {
            ShowOutgoingPlaceholder(number, name);
            return;
        }
        if (!_hub.IsConnected) throw new InvalidOperationException("Your phone is not connected, and Bluetooth calling is not set up.");
        await _hub.RequestAsync<Ack>(new CallDial(number));
        ShowOutgoingPlaceholder(number, name);
    }

    public async Task AnswerAsync()
    {
        _ringer.Stop();
        if (await TryPhoneAsync(new CallAnswer(_current?.Id))) return;
        if (await _hfp.AcceptAsync()) return;
        throw new InvalidOperationException("Could not answer. Allow \"Calls and caller ID\" in PhoneBridge on the phone.");
    }

    public async Task DeclineAsync()
    {
        _ringer.Stop();
        if (_current?.Id is string id) _declinedOnPc.Add(id);
        if (await TryPhoneAsync(new CallReject(_current?.Id))) return;
        if (await _hfp.RejectAsync()) return;
        throw new InvalidOperationException("Could not decline the call.");
    }

    public async Task HangUpAsync()
    {
        if (await TryPhoneAsync(new CallHangup(_current?.Id))) return;
        if (await _hfp.EndAsync()) return;
        throw new InvalidOperationException("Could not end the call.");
    }

    public async Task ToggleMuteAsync()
    {
        bool target = !Muted;
        bool ok = await _hfp.SetMuteAsync(target)
            || (_hfp.IsConnected && !AudioOnPhone && MicrophoneMute.TrySet(target, _log))
            || await TryPhoneAsync(new CallMute(target));
        if (ok) Muted = target;
    }

    public async Task ToggleHoldAsync()
    {
        if (await _hfp.SetHoldAsync(!OnHold)) OnHold = !OnHold;
    }

    public async Task ToggleAudioAsync()
    {
        if (await _hfp.SetAudioOnPhoneAsync(!AudioOnPhone)) AudioOnPhone = !AudioOnPhone;
    }

    public async Task SendDtmfAsync(string? digit)
    {
        if (string.IsNullOrEmpty(digit)) return;
        await _hfp.SendDtmfAsync(digit[0]);
    }

    private async Task<bool> TryPhoneAsync(IMessage command)
    {
        if (!_hub.IsConnected) return false;
        try
        {
            await _hub.RequestAsync<Ack>(command, TimeSpan.FromSeconds(10));
            return true;
        }
        catch (Exception e)
        {
            _log.Warn($"Phone could not do {command.GetType().Name}: {e.Message}");
            return false;
        }
    }

    // ------------------------------------------------------------------ state

    private void OnPhoneCallsChanged(IReadOnlyList<CallInfo> calls) => Update(PickPrimary(calls));

    private static CallInfo? PickPrimary(IReadOnlyList<CallInfo> calls) =>
        calls.FirstOrDefault(c => c.State == CallStates.Ringing && c.Direction == CallDirections.Incoming)
        ?? calls.FirstOrDefault(c => c.State == CallStates.Active)
        ?? calls.FirstOrDefault(c => c.State == CallStates.Dialing)
        ?? calls.FirstOrDefault(c => c.State == CallStates.Holding);

    private void Update(CallInfo? call)
    {
        if (call is null)
        {
            if (_current is not null && !_ended) EndCall();
            return;
        }

        // The phone may not know the number of a call dialed through Bluetooth; we do.
        if (call.Number is null && call.Direction != CallDirections.Incoming && _lastDialed is { } dialed && DateTime.Now - dialed.At < TimeSpan.FromMinutes(1))
            call = call with { Number = dialed.Number, Name = call.Name ?? dialed.Name };

        bool isNewCall = _current is null || _ended || _current.Id != call.Id;
        if (isNewCall)
        {
            Muted = false;
            OnHold = false;
            AudioOnPhone = !_hfp.IsConnected;
            ShowKeypad = false;
        }
        _ended = false;
        _current = call;
        if (call.State == CallStates.Holding) OnHold = true;

        bool ringing = call.State == CallStates.Ringing && call.Direction == CallDirections.Incoming;
        if (ringing && _settings.RingOnPc && !_hfp.InBandRinging) _ringer.Start();
        else _ringer.Stop();

        RaiseAll();
        if (_settings.ShowCallWindow) ShowWindow();
        if (call.Number is null && call.Direction == CallDirections.Incoming && _hfp.IsConnected) _ = FillCallerFromHfpAsync(call.Id);
    }

    /// <summary>
    /// If the phone could not read the caller's number, Windows usually has it from the Bluetooth
    /// hands-free link (caller ID is part of HFP), so take it from there.
    /// </summary>
    private async Task FillCallerFromHfpAsync(string callId)
    {
        for (int attempt = 0; attempt < 4 && _current?.Id == callId && _current.Number is null; attempt++)
        {
            var incoming = (await _hfp.GetCallsAsync()).FirstOrDefault(c => c.Incoming && !string.IsNullOrEmpty(c.Number));
            if (incoming is not null && _current?.Id == callId)
            {
                string? name = string.IsNullOrWhiteSpace(incoming.Name) || incoming.Name == incoming.Number ? null : incoming.Name;
                _current = _current with { Number = incoming.Number, Name = _current.Name ?? name };
                RaiseAll();
                return;
            }
            await Task.Delay(500);
        }
    }

    private void EndCall()
    {
        _ringer.Stop();
        _ended = true;
        RaiseAll();
        var endedId = _current?.Id;
        _ = Task.Delay(2500).ContinueWith(_ => Ui.Post(() =>
        {
            if (_ended && _current?.Id == endedId)
            {
                _current = null;
                _ended = false;
                RaiseAll();
                HideWindow();
            }
        }));
    }

    private void OnCallEnded(CallEnded ended)
    {
        bool declinedHere = _declinedOnPc.Remove(ended.Id);
        if (ended.Missed && !declinedHere && _settings.CallToasts) _toasts.ShowMissedCall(ended.Number, ended.Name);
    }

    private void ShowOutgoingPlaceholder(string number, string? name)
    {
        if (HasCall) return;
        string id = "dial-" + DateTime.Now.Ticks;
        // If the phone never reports the call (dial failed or was cancelled), drop the placeholder.
        _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => Ui.Post(() => { if (_current?.Id == id && !_ended) EndCall(); }));
        Update(new CallInfo
        {
            Id = id,
            State = CallStates.Dialing,
            Direction = CallDirections.Outgoing,
            Number = number,
            Name = name,
            StartedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
        });
    }

    private async Task OnTickAsync()
    {
        if (IsInCall) Raise(nameof(StatusText));

        // Without the Wi-Fi link, follow calls through Windows' Bluetooth line instead.
        if (_hub.IsConnected || !_hfp.IsConnected || !HfpService.CallControlSupported) return;
        if (_hfpPollCounter++ % 2 != 0) return;
        var calls = await _hfp.GetCallsAsync();
        Update(PickPrimary(calls.Select(ToCallInfo).ToList()));
    }

    private static CallInfo ToCallInfo(HfpCall call) => new()
    {
        Id = "hfp-" + call.CallId,
        Number = call.Number,
        Name = string.IsNullOrWhiteSpace(call.Name) || call.Name == call.Number ? null : call.Name,
        Direction = call.Incoming ? CallDirections.Incoming : CallDirections.Outgoing,
        State = call.Status switch
        {
            PhoneCallStatus.Incoming => CallStates.Ringing,
            PhoneCallStatus.Dialing => CallStates.Dialing,
            PhoneCallStatus.Talking => CallStates.Active,
            PhoneCallStatus.Held => CallStates.Holding,
            _ => CallStates.Disconnected,
        },
        StartedAt = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
    };

    private string Duration()
    {
        var since = _current?.ConnectedAt ?? _current?.StartedAt;
        if (since is null or 0) return "Connected";
        var elapsed = DateTimeOffset.Now - DateTimeOffset.FromUnixTimeMilliseconds(since.Value);
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"m\:ss");
    }

    private void RaiseAll()
    {
        foreach (var name in new[]
        {
            nameof(Current), nameof(HasCall), nameof(IsIncomingRinging), nameof(IsInCall), nameof(IsEnded),
            nameof(DisplayName), nameof(DisplayNumber), nameof(Initials), nameof(Photo), nameof(HasPhoto),
            nameof(StatusText), nameof(CanControlInCall), nameof(AudioRouteText),
        })
        {
            Raise(name);
        }
    }

    // ------------------------------------------------------------------ window

    public void ShowWindow()
    {
        _window ??= new CallWindow { DataContext = this };
        _window.ShowAtCorner();
    }

    public void HideWindow()
    {
        _window?.Hide();
    }

    // ------------------------------------------------------------------ helpers

    public static string CleanNumber(string number) =>
        new(number.Where(c => char.IsDigit(c) || c is '+' or '*' or '#' or ',' or ';').ToArray());

    private static string? FormatNumber(string? number) => string.IsNullOrWhiteSpace(number) ? null : number;

    public static ImageSource? DecodeImage(string? base64)
    {
        if (string.IsNullOrEmpty(base64)) return null;
        try
        {
            var image = new BitmapImage();
            using var stream = new MemoryStream(Convert.FromBase64String(base64));
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
