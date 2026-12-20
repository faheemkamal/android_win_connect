namespace PhoneBridge.App.Infrastructure;

/// <summary>
/// Keeps one PhoneBridge per user session. A second launch signals the first to show its
/// window and exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showSignal;
    private readonly bool _owned;
    private RegisteredWaitHandle? _registration;

    public SingleInstance(string name)
    {
        string session = Environment.UserName;
        _mutex = new Mutex(true, $@"Local\{name}-{session}-instance", out _owned);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}-{session}-show");
    }

    public bool IsFirst => _owned;

    public void SignalFirstInstance() => _showSignal.Set();

    public void ListenForShowRequests(Action onShow)
    {
        _registration = ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Ui.Post(onShow), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _registration?.Unregister(null);
        if (_owned) _mutex.ReleaseMutex();
        _mutex.Dispose();
        _showSignal.Dispose();
    }
}
