using System.Windows.Input;
using System.Windows.Media;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Services;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.ViewModels;

/// <summary>An action button on a notification row (needs both, for the command parameter).</summary>
public sealed record ActionRow(NotificationRow Parent, NotificationAction Action)
{
    public string Title => Action.Title;
}

public sealed class NotificationRow : ObservableObject
{
    private string _replyText = "";
    private bool _replying;

    public NotificationRow(PhoneNotification notification, ImageSource? icon)
    {
        Notification = notification;
        Icon = icon;
        LargeIcon = CallManager.DecodeImage(notification.LargeIcon);
    }

    public PhoneNotification Notification { get; }
    public ImageSource? Icon { get; }
    public ImageSource? LargeIcon { get; }
    public string Key => Notification.Key;
    public string AppName => Notification.AppName;
    public string? Title => Notification.Title;
    public string? Text => Notification.Text;
    public long Time => Notification.Time;
    public NotificationAction? ReplyAction => Notification.Actions.FirstOrDefault(a => a.IsReply);
    public bool CanReply => ReplyAction is not null;
    public IReadOnlyList<ActionRow> OtherActions => Notification.Actions.Where(a => !a.IsReply).Select(a => new ActionRow(this, a)).ToList();
    public bool CanDismiss => Notification.Clearable;

    public string ReplyText { get => _replyText; set => Set(ref _replyText, value); }
    public bool Replying { get => _replying; set => Set(ref _replying, value); }
}

/// <summary>Mirrored phone notifications, with dismiss, actions and reply, plus their toasts.</summary>
public sealed class NotificationsViewModel : ObservableObject
{
    private readonly PhoneHub _hub;
    private readonly ToastService _toasts;
    private readonly AppSettings _settings;
    private readonly ILog _log;
    private readonly Dictionary<string, ImageSource?> _icons = [];
    private readonly List<(string Text, DateTime At)> _recentSms = [];
    private string? _message;

    public NotificationsViewModel(PhoneHub hub, ToastService toasts, AppSettings settings, ILog log)
    {
        _hub = hub;
        _toasts = toasts;
        _settings = settings;
        _log = log;
        DismissCommand = new AsyncCommand(p => p is NotificationRow r ? DismissAsync(r.Key) : Task.CompletedTask);
        ClearAllCommand = new AsyncCommand(ClearAllAsync, () => Items.Any(i => i.CanDismiss));
        ActionCommand = new AsyncCommand(RunActionAsync);
        StartReplyCommand = new RelayCommand(p => { if (p is NotificationRow r) r.Replying = !r.Replying; });
        SendReplyCommand = new AsyncCommand(p => p is NotificationRow r ? SendReplyAsync(r) : Task.CompletedTask);
        MuteAppCommand = new RelayCommand(p =>
        {
            if (p is not NotificationRow r || _settings.MutedApps.Contains(r.Notification.PackageName)) return;
            _settings.MutedApps.Add(r.Notification.PackageName);
            _settings.Save();
            Message = $"Toasts from {r.AppName} are off. Turn them back on in Settings.";
        });
        RefreshCommand = new AsyncCommand(LoadAsync);

        hub.Connected += session => _ = LoadAsync();
        hub.Disconnected += () => Items.Clear();
        hub.NotificationPosted += OnPosted;
        hub.NotificationRemoved += OnRemoved;
        hub.SmsArrived += sms =>
        {
            if (sms.Message.Body is { } body) _recentSms.Add((body, DateTime.Now));
            _recentSms.RemoveAll(s => DateTime.Now - s.At > TimeSpan.FromMinutes(1));
        };
    }

    public ObservableCollection<NotificationRow> Items { get; } = [];
    public string? Message { get => _message; private set => Set(ref _message, value); }

    public ICommand DismissCommand { get; }
    public ICommand ClearAllCommand { get; }
    public ICommand ActionCommand { get; }
    public ICommand StartReplyCommand { get; }
    public ICommand SendReplyCommand { get; }
    public ICommand MuteAppCommand { get; }
    public ICommand RefreshCommand { get; }

    public async Task LoadAsync()
    {
        if (!_hub.IsConnected) return;
        try
        {
            Message = null;
            var list = await _hub.RequestAsync<NotifList>(new NotifListGet(), TimeSpan.FromSeconds(30));
            Items.Clear();
            foreach (var n in list.Notifications.OrderByDescending(n => n.Time)) Items.Add(new NotificationRow(n, IconFor(n)));
        }
        catch (RemoteErrorException e) when (e.Code == ErrorCodes.PermissionDenied)
        {
            Message = "Turn on \"Notifications from your apps\" in PhoneBridge on the phone to see notifications here.";
        }
        catch (Exception e)
        {
            _log.Warn("Loading notifications failed", e);
        }
    }

    private void OnPosted(PhoneNotification n)
    {
        var existing = Items.FirstOrDefault(i => i.Key == n.Key);
        bool isUpdate = existing is not null;
        if (existing is not null) Items.Remove(existing);
        Items.Insert(0, new NotificationRow(n, IconFor(n)));

        if (!_settings.NotificationToasts || _settings.MutedApps.Contains(n.PackageName)) return;
        if (isUpdate && existing!.Text == n.Text && existing.Title == n.Title) return;
        if (n.FromSmsApp && _settings.SmsToasts)
        {
            // The SMS app's notification usually repeats an SMS PhoneBridge shows on its own; the
            // two can arrive in either order, so wait briefly before deciding.
            _ = Task.Delay(1500).ContinueWith(_ => Ui.Post(() =>
            {
                if (_recentSms.Any(s => n.Text is not null && n.Text.Contains(s.Text, StringComparison.Ordinal))) return;
                if (Items.Any(i => i.Key == n.Key)) _toasts.ShowNotification(n, IconPathFor(n));
            }));
            return;
        }
        _toasts.ShowNotification(n, IconPathFor(n));
    }

    private void OnRemoved(string key)
    {
        var row = Items.FirstOrDefault(i => i.Key == key);
        if (row is not null) Items.Remove(row);
        _toasts.Remove("notif", key);
    }

    public async Task DismissAsync(string key)
    {
        try
        {
            await _hub.RequestAsync<Ack>(new NotifDismiss(key));
            OnRemoved(key);
        }
        catch (Exception e)
        {
            Message = "Could not dismiss: " + e.Message;
        }
    }

    private async Task ClearAllAsync()
    {
        foreach (var row in Items.Where(i => i.CanDismiss).ToList()) await DismissAsync(row.Key);
    }

    private async Task RunActionAsync(object? parameter)
    {
        if (parameter is ActionRow action) await InvokeActionAsync(action.Parent.Key, action.Action.Index);
    }

    public async Task InvokeActionAsync(string key, int index)
    {
        try
        {
            await _hub.RequestAsync<Ack>(new NotifAction(key, index));
        }
        catch (Exception e)
        {
            Message = "Action failed: " + e.Message;
        }
    }

    private async Task SendReplyAsync(NotificationRow row)
    {
        if (row.ReplyAction is not { } action || string.IsNullOrWhiteSpace(row.ReplyText)) return;
        try
        {
            await ReplyAsync(row.Key, action.Index, row.ReplyText.Trim());
            row.ReplyText = "";
            row.Replying = false;
        }
        catch (Exception e)
        {
            Message = "Reply failed: " + e.Message;
        }
    }

    public Task ReplyAsync(string key, int index, string text) => _hub.RequestAsync<Ack>(new NotifReply(key, index, text));

    private ImageSource? IconFor(PhoneNotification n)
    {
        if (n.Icon is not null)
        {
            _icons[n.PackageName] = CallManager.DecodeImage(n.Icon);
            SaveIcon(n.PackageName, n.Icon);
        }
        if (_icons.TryGetValue(n.PackageName, out var icon)) return icon;
        var path = Path.Combine(AppPaths.IconCache, Safe(n.PackageName) + ".png");
        if (File.Exists(path))
        {
            icon = CallManager.DecodeImage(Convert.ToBase64String(File.ReadAllBytes(path)));
            _icons[n.PackageName] = icon;
            return icon;
        }
        return null;
    }

    private static string? IconPathFor(PhoneNotification n)
    {
        var path = Path.Combine(AppPaths.IconCache, Safe(n.PackageName) + ".png");
        return File.Exists(path) ? path : null;
    }

    private void SaveIcon(string packageName, string base64)
    {
        try
        {
            File.WriteAllBytes(Path.Combine(AppPaths.IconCache, Safe(packageName) + ".png"), Convert.FromBase64String(base64));
        }
        catch (Exception e)
        {
            _log.Debug($"Could not cache icon: {e.Message}");
        }
    }

    private static string Safe(string name) => new(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_').ToArray());
}
