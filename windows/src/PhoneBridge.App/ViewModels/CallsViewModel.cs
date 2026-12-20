using System.Windows.Input;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.App.Services;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.ViewModels;

public sealed record ContactRow(string ContactId, string Name, string Number, string? Label)
{
    public string Detail => string.IsNullOrEmpty(Label) ? Number : $"{Label} · {Number}";
}

public sealed record CallLogRow(CallLogEntry Entry)
{
    public string Title => Entry.Name ?? Entry.Number ?? "Unknown";
    public string? Number => Entry.Number;
    public long Date => Entry.Date;
    public bool IsMissed => Entry.Type is "missed" or "rejected";
    public string Glyph => Entry.Type switch
    {
        "outgoing" => "↗",
        "missed" => "↙",
        "rejected" => "⊘",
        "blocked" => "⊘",
        "voicemail" => "✉",
        _ => "↙",
    };
    public string TypeText => Entry.Type switch
    {
        "incoming" => Entry.Duration > 0 ? $"Incoming · {FormatDuration(Entry.Duration)}" : "Incoming",
        "outgoing" => Entry.Duration > 0 ? $"Outgoing · {FormatDuration(Entry.Duration)}" : "Outgoing",
        "missed" => "Missed",
        "rejected" => "Declined",
        "blocked" => "Blocked",
        "voicemail" => "Voicemail",
        _ => "Call",
    };

    private static string FormatDuration(long seconds) =>
        seconds >= 3600 ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");
}

/// <summary>Dialer with contact search, plus the recent-calls list.</summary>
public sealed class CallsViewModel : ObservableObject
{
    private readonly PhoneHub _hub;
    private readonly CallManager _calls;
    private readonly ILog _log;
    private List<ContactRow> _allContacts = [];
    private string _dialText = "";
    private string? _dialName;
    private bool _loading;
    private string? _message;

    public CallsViewModel(PhoneHub hub, CallManager calls, HfpService hfp, ILog log)
    {
        _hub = hub;
        _calls = calls;
        _log = log;
        Hfp = hfp;
        DigitCommand = new RelayCommand(p => DialText += p as string);
        BackspaceCommand = new RelayCommand(() => { if (DialText.Length > 0) DialText = DialText[..^1]; });
        CallCommand = new AsyncCommand(CallAsync, () => CallManager.CleanNumber(DialText).Length > 0);
        CallContactCommand = new AsyncCommand(p => p is ContactRow c ? DialAsync(c.Number, c.Name) : Task.CompletedTask);
        CallBackCommand = new AsyncCommand(p => p is CallLogRow r && r.Number is not null ? DialAsync(r.Number, r.Entry.Name) : Task.CompletedTask);
        PickContactCommand = new RelayCommand(p => { if (p is ContactRow c) { DialText = c.Number; _dialName = c.Name; } });
        RefreshCommand = new AsyncCommand(RefreshAsync);

        hub.Connected += session => _ = RefreshAsync();
        hub.CallLogUpdated += () => _ = LoadCallLogAsync();
    }

    public HfpService Hfp { get; }
    public ObservableCollection<ContactRow> Matches { get; } = [];
    public ObservableCollection<CallLogRow> Recent { get; } = [];

    public ICommand DigitCommand { get; }
    public ICommand BackspaceCommand { get; }
    public ICommand CallCommand { get; }
    public ICommand CallContactCommand { get; }
    public ICommand CallBackCommand { get; }
    public ICommand PickContactCommand { get; }
    public ICommand RefreshCommand { get; }

    public string DialText
    {
        get => _dialText;
        set
        {
            if (!Set(ref _dialText, value)) return;
            _dialName = null;
            Filter();
        }
    }

    public bool Loading { get => _loading; private set => Set(ref _loading, value); }
    public string? Message { get => _message; private set => Set(ref _message, value); }

    /// <summary>Called from the tray menu, toasts and the Messages page.</summary>
    public async Task DialAsync(string number, string? name)
    {
        try
        {
            Message = null;
            await _calls.DialAsync(number, name);
        }
        catch (Exception e)
        {
            Message = e.Message;
        }
    }

    private Task CallAsync() => DialAsync(DialText, _dialName);

    public async Task RefreshAsync()
    {
        if (!_hub.IsConnected) return;
        Loading = true;
        try
        {
            await Task.WhenAll(LoadContactsAsync(), LoadCallLogAsync());
        }
        finally
        {
            Loading = false;
        }
    }

    private async Task LoadContactsAsync()
    {
        try
        {
            var list = await _hub.RequestAsync<ContactsList>(new ContactsGet(), TimeSpan.FromSeconds(60));
            _allContacts = list.Contacts
                .SelectMany(c => c.Numbers.Select(n => new ContactRow(c.Id, c.Name, n.Number, n.Label)))
                .ToList();
            Filter();
        }
        catch (RemoteErrorException e) when (e.Code == ErrorCodes.PermissionDenied)
        {
            Message = "Allow \"Calls and caller ID\" in PhoneBridge on the phone to see contacts.";
        }
        catch (Exception e)
        {
            _log.Warn("Loading contacts failed", e);
        }
    }

    private async Task LoadCallLogAsync()
    {
        if (!_hub.IsConnected) return;
        try
        {
            var log = await _hub.RequestAsync<CallLogList>(new CallLogGet(100));
            Recent.Clear();
            foreach (var entry in log.Entries) Recent.Add(new CallLogRow(entry));
        }
        catch (RemoteErrorException e) when (e.Code == ErrorCodes.PermissionDenied)
        {
            Message = "Allow \"Calls and caller ID\" in PhoneBridge on the phone to see recent calls.";
        }
        catch (Exception e)
        {
            _log.Warn("Loading the call log failed", e);
        }
    }

    private void Filter()
    {
        Matches.Clear();
        var text = DialText.Trim();
        if (text.Length == 0) return;
        var digits = new string(text.Where(char.IsDigit).ToArray());
        IEnumerable<ContactRow> hits = text.Any(char.IsLetter)
            ? _allContacts.Where(c => c.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            : digits.Length >= 2
                ? _allContacts.Where(c => new string(c.Number.Where(char.IsDigit).ToArray()).Contains(digits))
                : [];
        foreach (var hit in hits.Take(30)) Matches.Add(hit);
    }
}
