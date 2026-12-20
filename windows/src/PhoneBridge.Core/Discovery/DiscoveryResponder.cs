using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Util;

namespace PhoneBridge.Core.Discovery;

/// <summary>
/// Answers UDP discovery probes from phones (docs/PROTOCOL.md §2). The policy decides whether a
/// probe deserves an answer; returning null keeps the PC silent.
/// </summary>
public sealed class DiscoveryResponder : IDisposable
{
    private readonly UdpClient _udp;
    private readonly Func<DiscoverProbe, IPEndPoint, DiscoverAnnounce?> _policy;
    private readonly ILog _log;
    private readonly CancellationTokenSource _cts = new();

    public DiscoveryResponder(int port, Func<DiscoverProbe, IPEndPoint, DiscoverAnnounce?> policy, ILog log)
    {
        _policy = policy;
        _log = log;
        _udp = new UdpClient(AddressFamily.InterNetwork);
        if (OperatingSystem.IsWindows())
        {
            // Stop ICMP "port unreachable" from an earlier reply surfacing as a receive error (WSAECONNRESET).
            const int SIO_UDP_CONNRESET = -1744830452;
            _udp.Client.IOControl(SIO_UDP_CONNRESET, [0, 0, 0, 0], null);
        }
        _udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
        _udp.EnableBroadcast = true;
    }

    public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

    public void Start() => _ = Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _udp.ReceiveAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException e)
            {
                _log.Debug($"Discovery receive error: {e.SocketErrorCode}");
                continue;
            }

            if (result.Buffer.Length is 0 or > 4096) continue;
            DiscoverProbe? probe;
            try
            {
                probe = JsonSerializer.Deserialize<DiscoverProbe>(result.Buffer, MessageSerializer.Options);
            }
            catch (JsonException)
            {
                continue;
            }
            if (probe is null || probe.Type != "discover" || string.IsNullOrEmpty(probe.DeviceId)) continue;

            DiscoverAnnounce? reply;
            try
            {
                reply = _policy(probe, result.RemoteEndPoint);
            }
            catch (Exception e)
            {
                _log.Error("Discovery policy failed", e);
                continue;
            }
            if (reply is null) continue;

            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(reply, MessageSerializer.Options);
                await _udp.SendAsync(bytes, result.RemoteEndPoint, _cts.Token).ConfigureAwait(false);
                _log.Debug($"Answered discovery from {probe.DeviceName} at {result.RemoteEndPoint}");
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                _log.Debug($"Could not answer discovery: {e.Message}");
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
    }
}
