using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Util;

namespace PhoneBridge.Core.Server;

public sealed class SessionClosedException(Exception? inner = null)
    : Exception("The phone connection is closed", inner);

public sealed class RemoteErrorException(string code, string? message)
    : Exception(message ?? code)
{
    public string Code { get; } = code;
}

/// <summary>
/// An established, authenticated connection to a paired phone. Thread-safe: messages can be sent
/// from any thread. Events are raised on the connection's background thread.
/// </summary>
public sealed class PhoneSession : IAsyncDisposable
{
    private readonly TcpClient? _tcp;
    private readonly Stream _stream;
    private readonly ILog _log;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<Envelope>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _nextId;
    private int _closed;
    private long _lastReceive = Environment.TickCount64;
    private long _lastSend = Environment.TickCount64;

    internal PhoneSession(TcpClient? tcp, Stream stream, PairedPhone phone, Hello hello, IPEndPoint? remote, ILog log)
    {
        _tcp = tcp;
        _stream = stream;
        Phone = phone;
        Hello = hello;
        RemoteEndPoint = remote;
        _log = log;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public PairedPhone Phone { get; }
    public Hello Hello { get; }
    public IPEndPoint? RemoteEndPoint { get; }
    public DateTimeOffset ConnectedAt { get; } = DateTimeOffset.Now;
    public bool IsClosed => Volatile.Read(ref _closed) == 1;
    public Task Completion => _completion.Task;

    /// <summary>Every message that is not a reply to one of our requests, a ping or a pong.</summary>
    public event Action<PhoneSession, Envelope>? MessageReceived;
    public event Action<PhoneSession, Exception?>? Closed;

    internal void Start()
    {
        _ = Task.Run(ReadLoopAsync);
        _ = Task.Run(KeepAliveLoopAsync);
    }

    public Task SendAsync(IMessage message, CancellationToken ct = default) => SendRawAsync(message, null, null, ct);

    public Task ReplyAsync(int replyTo, IMessage message, CancellationToken ct = default) =>
        SendRawAsync(message, null, replyTo, ct);

    /// <summary>Sends a request and waits for its reply. An <c>error</c> reply throws <see cref="RemoteErrorException"/>.</summary>
    public async Task<Envelope> RequestAsync(IMessage message, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        int id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            await SendRawAsync(message, id, null, ct).ConfigureAwait(false);
            var reply = await tcs.Task.WaitAsync(timeout ?? ProtocolConstants.DefaultRequestTimeout, ct).ConfigureAwait(false);
            if (reply.Body is ErrorMessage error) throw new RemoteErrorException(error.Code, error.Message);
            return reply;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async Task<T> RequestAsync<T>(IMessage message, TimeSpan? timeout = null, CancellationToken ct = default)
        where T : class, IMessage
    {
        var reply = await RequestAsync(message, timeout, ct).ConfigureAwait(false);
        return reply.Body as T ?? throw new ProtocolException($"Expected a {typeof(T).Name} reply but got '{reply.Type}'");
    }

    public async Task CloseAsync(Exception? reason = null)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1) return;
        _cts.Cancel();
        try { _stream.Dispose(); } catch { /* already broken */ }
        try { _tcp?.Dispose(); } catch { /* already broken */ }
        foreach (var pending in _pending.Values) pending.TrySetException(new SessionClosedException(reason));
        _pending.Clear();
        if (reason is null) _log.Info($"Session {Id} with {Phone.DeviceName} closed");
        else _log.Info($"Session {Id} with {Phone.DeviceName} closed: {reason.Message}");
        _completion.TrySetResult();
        try { Closed?.Invoke(this, reason); }
        catch (Exception e) { _log.Error("Closed handler failed", e); }
        await Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(CloseAsync());

    private async Task SendRawAsync(IMessage message, int? id, int? replyTo, CancellationToken ct)
    {
        if (IsClosed) throw new SessionClosedException();
        var frame = FrameCodec.Encode(ProtocolConstants.FrameKindJson, MessageSerializer.Serialize(message, id, replyTo));
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(frame, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
            Volatile.Write(ref _lastSend, Environment.TickCount64);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
        {
            _ = CloseAsync(e);
            throw new SessionClosedException(e);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? error = null;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var frame = await FrameCodec.ReadAsync(_stream, _cts.Token).ConfigureAwait(false);
                if (frame is null) break;
                Volatile.Write(ref _lastReceive, Environment.TickCount64);
                if (frame.Value.Kind != ProtocolConstants.FrameKindJson) continue;

                Envelope envelope;
                try
                {
                    envelope = MessageSerializer.Deserialize(frame.Value.Payload);
                }
                catch (ProtocolException e)
                {
                    _log.Warn($"Ignoring a malformed message from {Phone.DeviceName}: {e.Message}");
                    continue;
                }
                await DispatchAsync(envelope).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (!IsClosed)
        {
            error = e;
        }
        catch (Exception) { }
        await CloseAsync(error).ConfigureAwait(false);
    }

    private async Task DispatchAsync(Envelope envelope)
    {
        if (envelope.ReplyTo is int replyTo && _pending.TryRemove(replyTo, out var waiter))
        {
            waiter.TrySetResult(envelope);
            return;
        }
        switch (envelope.Body)
        {
            case Ping:
                try { await SendAsync(new Pong()).ConfigureAwait(false); }
                catch (SessionClosedException) { }
                return;
            case Pong:
                return;
            case Unpair:
                _log.Info($"{Phone.DeviceName} removed the pairing");
                break;
        }
        try
        {
            MessageReceived?.Invoke(this, envelope);
        }
        catch (Exception e)
        {
            _log.Error($"Handler for '{envelope.Type}' failed", e);
        }
    }

    private async Task KeepAliveLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
            {
                long now = Environment.TickCount64;
                if (now - Volatile.Read(ref _lastReceive) > ProtocolConstants.DeadTimeout.TotalMilliseconds)
                {
                    await CloseAsync(new TimeoutException("No data from the phone for 60 seconds")).ConfigureAwait(false);
                    return;
                }
                if (now - Volatile.Read(ref _lastSend) > ProtocolConstants.PingInterval.TotalMilliseconds)
                {
                    try { await SendAsync(new Ping(), _cts.Token).ConfigureAwait(false); }
                    catch (SessionClosedException) { return; }
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
