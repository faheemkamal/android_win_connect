using System.Windows.Input;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Services;

namespace PhoneBridge.App.ViewModels;

public enum Page { Calls = 0, Messages = 1, Notifications = 2, Settings = 3 }

public sealed class MainViewModel : ObservableObject
{
    private int _selectedIndex;
    private string? _error;
    private CancellationTokenSource? _errorTimer;

    public MainViewModel(PhoneHub hub, HfpService hfp, CallManager calls, CallsViewModel callsPage, MessagesViewModel messagesPage,
        NotificationsViewModel notificationsPage, SettingsViewModel settingsPage)
    {
        Hub = hub;
        Hfp = hfp;
        CallManager = calls;
        CallsPage = callsPage;
        MessagesPage = messagesPage;
        NotificationsPage = notificationsPage;
        SettingsPage = settingsPage;
        GoToSettingsCommand = new RelayCommand(() => Navigate(Page.Settings));
        DismissErrorCommand = new RelayCommand(() => Error = null);
        ShowCallCommand = new RelayCommand(() => CallManager.ShowWindow(), () => CallManager.HasCall);

        hub.PropertyChanged += (_, _) => RaiseStatus();
        hub.PairedPhones.CollectionChanged += (_, _) => RaiseStatus();
        hfp.PropertyChanged += (_, _) => RaiseStatus();
        messagesPage.CallRequested += (number, name) => _ = callsPage.DialAsync(number, name);
        Ui.ErrorSink = e => Error = e.Message;
    }

    public PhoneHub Hub { get; }
    public HfpService Hfp { get; }
    public CallManager CallManager { get; }
    public CallsViewModel CallsPage { get; }
    public MessagesViewModel MessagesPage { get; }
    public NotificationsViewModel NotificationsPage { get; }
    public SettingsViewModel SettingsPage { get; }

    public ICommand GoToSettingsCommand { get; }
    public ICommand DismissErrorCommand { get; }
    public ICommand ShowCallCommand { get; }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (!Set(ref _selectedIndex, value)) return;
            Raise(nameof(CurrentPage));
            if ((Page)value == Page.Settings) _ = SettingsPage.LoadDevicesAsync();
        }
    }

    public object CurrentPage => (Page)_selectedIndex switch
    {
        Page.Messages => MessagesPage,
        Page.Notifications => NotificationsPage,
        Page.Settings => SettingsPage,
        _ => CallsPage,
    };

    public void Navigate(Page page) => SelectedIndex = (int)page;

    public string PhoneTitle => Hub.IsConnected ? Hub.PhoneName ?? "Phone" : Hub.PairedPhones.Count == 0 ? "No phone yet" : Hub.PairedPhones[0].DeviceName;

    public string ConnectionText => Hub.IsConnected ? "Connected over Wi-Fi" : Hub.PairedPhones.Count == 0 ? "Pair a phone in Settings" : "Not connected";

    public string BluetoothText => Hfp.State switch
    {
        HfpState.Connected => "Calls: audio on this PC",
        HfpState.Unavailable => "Calls: install the package for PC audio",
        HfpState.Connecting => "Calls: connecting Bluetooth…",
        _ => "Calls: Bluetooth not connected",
    };

    public bool ShowBanner => !Hub.IsConnected;

    public string BannerText => Hub.PairedPhones.Count == 0
        ? "Pair your phone to get started: open Settings and click \"Add phone\"."
        : "Waiting for your phone. Make sure PhoneBridge runs on it and both devices are on the same Wi-Fi.";

    public string? Error
    {
        get => _error;
        set
        {
            Set(ref _error, value);
            _errorTimer?.Cancel();
            if (value is null) return;
            _errorTimer = new CancellationTokenSource();
            var token = _errorTimer.Token;
            _ = Task.Delay(TimeSpan.FromSeconds(12), token).ContinueWith(t => { if (!t.IsCanceled) Ui.Post(() => Error = null); }, TaskScheduler.Default);
        }
    }

    private void RaiseStatus()
    {
        Raise(nameof(PhoneTitle));
        Raise(nameof(ConnectionText));
        Raise(nameof(BluetoothText));
        Raise(nameof(ShowBanner));
        Raise(nameof(BannerText));
    }
}
