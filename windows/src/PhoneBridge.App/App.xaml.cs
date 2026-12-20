using System.Net.Sockets;
using System.Windows;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Services;
using PhoneBridge.App.ViewModels;
using PhoneBridge.App.Views;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private FileLog? _log;
    private AppSettings _settings = new();
    private PhoneHub? _hub;
    private HfpService? _hfp;
    private ToastService? _toasts;
    private CallManager? _calls;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private MainViewModel? _vm;
    private bool _exiting;
    private readonly List<ToastActivation> _pendingActivations = [];

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instance = new SingleInstance("PhoneBridge");
        if (!_instance.IsFirst)
        {
            _instance.SignalFirstInstance();
            Shutdown();
            return;
        }

        _log = new FileLog(AppPaths.Logs);
        _log.Info($"PhoneBridge {PackageInfo.Version} starting (packaged: {PackageInfo.HasIdentity}, Windows {Environment.OSVersion.Version})");
        DispatcherUnhandledException += (_, args) =>
        {
            _log.Error("Unhandled UI exception", args.Exception);
            args.Handled = true;
            Ui.ReportError(args.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => _log.Error("Unhandled exception", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _log.Warn("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // Subscribe to toast clicks first: a click can be what launched the app.
        _toasts = new ToastService(_log);
        _toasts.Activated += activation =>
        {
            if (_vm is null) _pendingActivations.Add(activation);
            else OnToastActivated(activation);
        };
        _toasts.Initialize();

        try
        {
            _settings = AppSettings.Load();
            var identity = IdentityStore.LoadOrCreate(_log);
            var bluetoothAddress = await SystemInfo.GetBluetoothAddressAsync();

            _hub = new PhoneHub(identity, _log, bluetoothAddress);
            _hfp = new HfpService(_log);
            _calls = new CallManager(_hub, _hfp, _settings, _toasts, _log);

            var callsPage = new CallsViewModel(_hub, _calls, _hfp, _log);
            var messagesPage = new MessagesViewModel(_hub, _log);
            var notificationsPage = new NotificationsViewModel(_hub, _toasts, _settings, _log);
            var settingsPage = new SettingsViewModel(_hub, _hfp, _settings, _log);
            _vm = new MainViewModel(_hub, _hfp, _calls, callsPage, messagesPage, notificationsPage, settingsPage);

            _window = new MainWindow { DataContext = _vm };
            _window.HiddenToTray += OnHiddenToTray;
            _tray = new TrayIcon(
                open: ShowMain,
                dial: () => { ShowMain(); _vm.Navigate(Page.Calls); },
                messages: () => { ShowMain(); _vm.Navigate(Page.Messages); },
                addPhone: () => { ShowMain(); _vm.Navigate(Page.Settings); settingsPage.StartPairing(); },
                exit: ExitApp);
            _instance.ListenForShowRequests(ShowMain);

            _hub.SmsArrived += sms => { if (_settings.SmsToasts) _toasts.ShowSms(sms); };
            _hub.PairingRequested += request =>
            {
                settingsPage.OnPairingRequested(request);
                ShowMain();
                _vm.Navigate(Page.Settings);
            };
            _hub.Connected += session =>
            {
                UpdateTray();
                // First connection: use the phone's Bluetooth name to pick it for call audio.
                if (_settings.HfpEnabled && _settings.HfpDeviceId is null) _ = AutoSelectHfpAsync(session.Hello.BluetoothName);
            };
            _hub.Disconnected += UpdateTray;
            _hub.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(PhoneHub.Status)) UpdateTray(); };

            StartServer();

            if (_settings.HfpEnabled)
            {
                if (_settings.HfpDeviceId is not null) _ = _hfp.ConnectAsync(_settings.HfpDeviceId, _settings.HfpDeviceName);
                else _ = AutoSelectHfpAsync(null);
            }

            if (!StartupRegistration.LaunchedAtStartup(e.Args)) ShowMain();
            if (_hub.PairedPhones.Count == 0)
            {
                _vm.Navigate(Page.Settings);
                ShowMain();
            }
            UpdateTray();
            foreach (var activation in _pendingActivations) OnToastActivated(activation);
            _pendingActivations.Clear();
        }
        catch (Exception ex)
        {
            _log.Error("Startup failed", ex);
            MessageBox.Show($"PhoneBridge could not start:\n\n{ex.Message}\n\nDetails are in {_log.FilePath}", "PhoneBridge", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void StartServer()
    {
        try
        {
            _hub!.Start();
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            _log!.Error("Port in use", ex);
            Ui.ReportError(new InvalidOperationException("Another program is using port 48170 or 48171, so phones cannot connect. Close it and restart PhoneBridge."));
        }
    }

    private async Task AutoSelectHfpAsync(string? phoneBluetoothName)
    {
        var device = await _hfp!.AutoSelectAsync(null, phoneBluetoothName);
        if (device is null) return;
        _settings.HfpDeviceId = device.Id;
        _settings.HfpDeviceName = device.Name;
        _settings.Save();
    }

    private void OnToastActivated(ToastActivation a)
    {
        var vm = _vm!;
        switch (a.Action)
        {
            case "smsReply":
                if (a.Get("address") is { Length: > 0 } address && !string.IsNullOrWhiteSpace(a.ReplyText))
                    _ = Guard(vm.MessagesPage.QuickReplyAsync(address, a.ReplyText.Trim()));
                break;
            case "openThread":
                ShowMain();
                vm.Navigate(Page.Messages);
                if (a.Get("address") is { Length: > 0 } threadAddress) vm.MessagesPage.OpenAddress(threadAddress);
                break;
            case "notifReply":
                if (a.Get("key") is { } replyKey && int.TryParse(a.Get("index"), out int replyIndex) && !string.IsNullOrWhiteSpace(a.ReplyText))
                    _ = Guard(vm.NotificationsPage.ReplyAsync(replyKey, replyIndex, a.ReplyText.Trim()));
                break;
            case "notifAction":
                if (a.Get("key") is { } actionKey && int.TryParse(a.Get("index"), out int actionIndex))
                    _ = Guard(vm.NotificationsPage.InvokeActionAsync(actionKey, actionIndex));
                break;
            case "notifDismiss":
                if (a.Get("key") is { } dismissKey) _ = Guard(vm.NotificationsPage.DismissAsync(dismissKey));
                break;
            case "notifications":
                ShowMain();
                vm.Navigate(Page.Notifications);
                break;
            case "callBack":
                if (a.Get("number") is { Length: > 0 } number) _ = Guard(vm.CallsPage.DialAsync(number, null));
                break;
            case "message":
                ShowMain();
                vm.Navigate(Page.Messages);
                if (a.Get("number") is { Length: > 0 } messageNumber) vm.MessagesPage.OpenAddress(messageNumber);
                break;
            case "calls":
                ShowMain();
                vm.Navigate(Page.Calls);
                break;
            default:
                ShowMain();
                break;
        }
    }

    private async Task Guard(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception e)
        {
            _log?.Warn("Toast action failed", e);
            _toasts?.ShowInfo("PhoneBridge", e.Message);
        }
    }

    private void ShowMain() => _window?.BringToFront();

    private void OnHiddenToTray()
    {
        if (_settings.TrayHintShown || _exiting) return;
        _settings.TrayHintShown = true;
        _settings.Save();
        _tray?.ShowBalloon("PhoneBridge is still running", "Calls, messages and notifications keep arriving. Right-click the tray icon to exit.");
    }

    private void UpdateTray()
    {
        if (_hub is null || _tray is null) return;
        _tray.SetStatus(_hub.IsConnected
            ? $"PhoneBridge: {_hub.PhoneName} connected{(string.IsNullOrEmpty(_hub.BatteryText) ? "" : " · " + _hub.BatteryText)}"
            : "PhoneBridge: phone not connected");
    }

    private async void ExitApp()
    {
        _exiting = true;
        _log?.Info("Exiting");
        if (_window is not null)
        {
            _window.AllowClose = true;
            _window.Close();
        }
        _calls?.HideWindow();
        _tray?.Dispose();
        _hfp?.Dispose();
        if (_hub is not null) await _hub.DisposeAsync();
        _instance?.Dispose();
        Shutdown();
    }
}
