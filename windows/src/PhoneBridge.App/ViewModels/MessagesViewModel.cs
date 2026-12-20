using System.Windows.Input;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Services;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.ViewModels;

public sealed class ThreadRow : ObservableObject
{
    private SmsThread _thread;

    public ThreadRow(SmsThread thread) => _thread = thread;

    public SmsThread Thread
    {
        get => _thread;
        set
        {
            _thread = value;
            Raise(nameof(Title));
            Raise(nameof(Snippet));
            Raise(nameof(Date));
            Raise(nameof(Unread));
            Raise(nameof(HasUnread));
        }
    }

    public long ThreadId => _thread.ThreadId;
    public string Title => string.Join(", ", _thread.Addresses.Select((a, i) => _thread.Names.ElementAtOrDefault(i) ?? a));
    public string Snippet => (_thread.LastFromMe ? "You: " : "") + (_thread.Snippet ?? "");
    public long Date => _thread.Date;
    public int Unread => _thread.Unread;
    public bool HasUnread => _thread.Unread > 0;
}

public sealed record MessageRow(SmsMessage Message)
{
    public bool IsFromMe => Message.IsFromMe;
    public string Body => Message.Body ?? (Message.HasAttachment ? "[Attachment, open on your phone]" : "");
    public long Date => Message.Date;
    public bool Failed => Message.Box == "failed";
    public string? Note => Message.Box switch
    {
        "failed" => "Not sent",
        "outbox" or "queued" => "Sending…",
        _ => Message.HasAttachment && Message.Body is not null ? "Has an attachment" : null,
    };
}

/// <summary>SMS conversations: list, thread view, compose and new message.</summary>
public sealed class MessagesViewModel : ObservableObject
{
    private readonly PhoneHub _hub;
    private readonly ILog _log;
    private ThreadRow? _selected;
    private string _compose = "";
    private string _newRecipient = "";
    private bool _isNew;
    private bool _sending;
    private string? _message;
    private string? _pendingAddress;

    public MessagesViewModel(PhoneHub hub, ILog log)
    {
        _hub = hub;
        _log = log;
        SendCommand = new AsyncCommand(SendAsync, () => !_sending && Compose.Trim().Length > 0 && (Selected is not null || (IsNew && NewRecipient.Trim().Length > 0)));
        NewMessageCommand = new RelayCommand(() => StartNewMessage(""));
        RefreshCommand = new AsyncCommand(LoadThreadsAsync);
        CallCommand = new RelayCommand(() =>
        {
            var address = Selected?.Thread.Addresses.FirstOrDefault();
            if (address is not null) CallRequested?.Invoke(address, Selected!.Title);
        }, () => Selected is not null);

        hub.Connected += session => _ = LoadThreadsAsync();
        hub.SmsUpdated += threadId => _ = OnSmsChangedAsync(threadId);
        hub.SmsArrived += sms => _ = OnSmsChangedAsync(sms.Message.ThreadId == 0 ? null : sms.Message.ThreadId);
    }

    public ObservableCollection<ThreadRow> Threads { get; } = [];
    public ObservableCollection<MessageRow> Messages { get; } = [];

    public ICommand SendCommand { get; }
    public ICommand NewMessageCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand CallCommand { get; }

    public event Action<string, string?>? CallRequested;

    public ThreadRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            if (value is not null) IsNew = false;
            Raise(nameof(HeaderTitle));
            Raise(nameof(HeaderDetail));
            _ = LoadMessagesAsync();
        }
    }

    public string Compose { get => _compose; set => Set(ref _compose, value); }
    public string NewRecipient { get => _newRecipient; set => Set(ref _newRecipient, value); }
    public bool IsNew { get => _isNew; private set { Set(ref _isNew, value); Raise(nameof(HeaderTitle)); } }
    public string? Message { get => _message; private set => Set(ref _message, value); }

    public string HeaderTitle => IsNew ? "New message" : Selected?.Title ?? "Messages";
    public string? HeaderDetail => Selected is { } s && s.Thread.Names.Any(n => n is not null) ? string.Join(", ", s.Thread.Addresses) : null;

    public void StartNewMessage(string recipient)
    {
        Selected = null;
        Messages.Clear();
        NewRecipient = recipient;
        IsNew = true;
    }

    /// <summary>Opens the conversation with this address (from a toast), or a new message to it.</summary>
    public void OpenAddress(string address)
    {
        var match = Threads.FirstOrDefault(t => t.Thread.Addresses.Any(a => SameNumber(a, address)));
        if (match is not null) Selected = match;
        else
        {
            _pendingAddress = address;
            StartNewMessage(address);
        }
    }

    public async Task LoadThreadsAsync()
    {
        if (!_hub.IsConnected) return;
        try
        {
            Message = null;
            var result = await _hub.RequestAsync<SmsThreads>(new SmsThreadsGet(100), TimeSpan.FromSeconds(60));
            long? selectedId = Selected?.ThreadId;
            var existing = Threads.ToDictionary(t => t.ThreadId);
            Threads.Clear();
            foreach (var thread in result.Threads.OrderByDescending(t => t.Date))
            {
                if (existing.TryGetValue(thread.ThreadId, out var row)) row.Thread = thread;
                else row = new ThreadRow(thread);
                Threads.Add(row);
            }
            if (selectedId is not null) _selected = Threads.FirstOrDefault(t => t.ThreadId == selectedId);
            Raise(nameof(Selected));
            if (_pendingAddress is not null)
            {
                var match = Threads.FirstOrDefault(t => t.Thread.Addresses.Any(a => SameNumber(a, _pendingAddress)));
                if (match is not null)
                {
                    _pendingAddress = null;
                    Selected = match;
                }
            }
        }
        catch (RemoteErrorException e) when (e.Code == ErrorCodes.PermissionDenied)
        {
            Message = "Allow \"Text messages\" in PhoneBridge on the phone to see your SMS.";
        }
        catch (Exception e)
        {
            _log.Warn("Loading conversations failed", e);
            Message = "Could not load conversations: " + e.Message;
        }
    }

    private async Task LoadMessagesAsync()
    {
        var thread = Selected;
        Messages.Clear();
        if (thread is null || !_hub.IsConnected) return;
        try
        {
            var result = await _hub.RequestAsync<SmsMessages>(new SmsMessagesGet(thread.ThreadId, 100));
            if (Selected != thread) return;
            Messages.Clear();
            foreach (var message in result.Messages) Messages.Add(new MessageRow(message));
        }
        catch (Exception e)
        {
            _log.Warn("Loading messages failed", e);
            Message = "Could not load messages: " + e.Message;
        }
    }

    private async Task OnSmsChangedAsync(long? threadId)
    {
        await LoadThreadsAsync();
        if (Selected is not null && (threadId is null || threadId == Selected.ThreadId)) await LoadMessagesAsync();
    }

    private async Task SendAsync()
    {
        var addresses = IsNew
            ? NewRecipient.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            : Selected?.Thread.Addresses.ToList() ?? [];
        if (addresses.Count == 0) return;
        string body = Compose.Trim();
        _sending = true;
        try
        {
            Message = null;
            var result = await _hub.RequestAsync<SmsSendResult>(new SmsSend(addresses, body), TimeSpan.FromSeconds(90));
            if (result.Ok)
            {
                Compose = "";
                if (IsNew) _pendingAddress = addresses[0];
                Messages.Add(new MessageRow(new SmsMessage
                {
                    Id = "local-" + DateTime.Now.Ticks,
                    ThreadId = Selected?.ThreadId ?? 0,
                    Address = addresses[0],
                    Body = body,
                    Date = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                    Box = "sent",
                    Read = true,
                }));
            }
            else
            {
                Message = "Not sent: " + (result.Error ?? "unknown error");
            }
        }
        catch (Exception e)
        {
            Message = "Not sent: " + e.Message;
        }
        finally
        {
            _sending = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Sends a reply typed into an SMS toast.</summary>
    public async Task QuickReplyAsync(string address, string text)
    {
        var result = await _hub.RequestAsync<SmsSendResult>(new SmsSend([address], text), TimeSpan.FromSeconds(90));
        if (!result.Ok) throw new InvalidOperationException("Reply not sent: " + result.Error);
    }

    public static bool SameNumber(string a, string b)
    {
        static string Digits(string s) => new(s.Where(char.IsDigit).ToArray());
        string da = Digits(a), db = Digits(b);
        if (da.Length == 0 || db.Length == 0) return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        // Compare the last 9 digits so "+1 555 123 4567" matches "5551234567".
        int n = Math.Min(9, Math.Min(da.Length, db.Length));
        return da[^n..] == db[^n..];
    }
}
