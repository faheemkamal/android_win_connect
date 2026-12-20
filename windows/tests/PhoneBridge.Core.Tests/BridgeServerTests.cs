using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

namespace PhoneBridge.Core.Tests;

public sealed class BridgeServerTests : IAsyncLifetime
{
    private readonly DeviceIdentity _pcIdentity = DeviceIdentity.Create("pc-under-test");
    private readonly InMemoryPairedPhoneStore _store = new();
    private BridgeServer _server = null!;

    public ValueTask InitializeAsync()
    {
        _server = CreateServer(autoAccept: false);
        return ValueTask.CompletedTask;
    }

    private BridgeServer CreateServer(bool autoAccept)
    {
        var server = new BridgeServer(_pcIdentity, _store, new BridgeServerOptions
        {
            TcpPort = 0,
            UdpPort = 0,
            DeviceName = "Test PC",
            AutoAcceptPairing = autoAccept,
            BluetoothAddressProvider = () => "A4:C3:F0:11:22:33",
        }, new ConsoleLog("[server] "));
        server.Start();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _pcIdentity.Dispose();
    }

    private async Task<(FakePhone Phone, PhoneSession Session)> PairAsync(DeviceIdentity phoneIdentity)
    {
        var sessionStarted = new TaskCompletionSource<PhoneSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestSeen = new TaskCompletionSource<PairingRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.SessionStarted += s => sessionStarted.TrySetResult(s);
        _server.PairingRequested += r => requestSeen.TrySetResult(r);
        _server.StartPairingMode();

        var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        var phoneCode = await phone.StartPairingAsync();
        var request = await requestSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(phoneCode, request.Code);
        Assert.Equal("Test Phone", request.PhoneName);

        await phone.SendAsync(new PairConfirm(true));
        request.Accept();
        var pcConfirm = (await phone.ReadAsync()).As<PairConfirm>()!;
        Assert.True(pcConfirm.Accepted);

        var session = await sessionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        return (phone, session);
    }

    [Fact]
    public async Task PairingPinsThePhoneAndStartsASession()
    {
        using var phoneIdentity = DeviceIdentity.Create("phone-1");
        var (phone, session) = await PairAsync(phoneIdentity);
        await using var _ = phone;

        var stored = _store.FindByFingerprint(phoneIdentity.Fingerprint);
        Assert.NotNull(stored);
        Assert.Equal("phone-1", stored.DeviceId);
        Assert.Equal("Test Phone BT", stored.BluetoothName);
        Assert.False(_server.IsPairingMode);
        Assert.Equal("phone-1", session.Phone.DeviceId);
    }

    [Fact]
    public async Task PairedPhoneReconnectsAndExchangesMessages()
    {
        using var phoneIdentity = DeviceIdentity.Create("phone-2");
        var (first, _) = await PairAsync(phoneIdentity);
        await first.DisposeAsync();

        var started = new TaskCompletionSource<PhoneSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.SessionStarted += s => { if (!started.Task.IsCompleted) started.TrySetResult(s); };

        // The first session's close and the second session's start can interleave; wait for the new one.
        await Task.Delay(200);
        started = new TaskCompletionSource<PhoneSession>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        await phone.SendAsync(phone.HelloFor(Intents.Connect));
        var pcHello = (await phone.ReadAsync()).As<Hello>()!;
        Assert.True(pcHello.Paired);
        Assert.Equal("A4:C3:F0:11:22:33", pcHello.BluetoothAddress);
        Assert.Equal(_pcIdentity.Fingerprint, phone.PcFingerprint);

        var session = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Phone → PC event
        var received = new TaskCompletionSource<Envelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.MessageReceived += (_, e) => received.TrySetResult(e);
        await phone.SendAsync(new CallStateMessage([new CallInfo { Id = "c1", State = CallStates.Ringing, Number = "+1555" }]));
        var callState = (await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).As<CallStateMessage>()!;
        Assert.Equal("+1555", callState.Calls.Single().Number);

        // PC → phone request with a typed reply
        var request = session.RequestAsync<ContactsList>(new ContactsGet());
        var (_, contactsGet) = await phone.ReadUntilAsync<ContactsGet>();
        await phone.SendAsync(new ContactsList([new Contact { Id = "1", Name = "Alice", Numbers = [new ContactPhone("+1555", "Mobile")] }]),
            replyTo: contactsGet.Id);
        var contacts = await request.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Alice", contacts.Contacts.Single().Name);

        // Error replies surface as RemoteErrorException
        var dial = session.RequestAsync<Ack>(new CallDial("+1555"));
        var (_, dialEnvelope) = await phone.ReadUntilAsync<CallDial>();
        await phone.SendAsync(new ErrorMessage(ErrorCodes.PermissionDenied, "no CALL_PHONE"), replyTo: dialEnvelope.Id);
        var error = await Assert.ThrowsAsync<RemoteErrorException>(() => dial);
        Assert.Equal(ErrorCodes.PermissionDenied, error.Code);

        // Ping is answered automatically
        await phone.SendAsync(new Ping());
        await phone.ReadUntilAsync<Pong>();
    }

    [Fact]
    public async Task UnknownPhoneIsRejectedWithNotPaired()
    {
        using var stranger = DeviceIdentity.Create("stranger");
        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, stranger);
        await phone.SendAsync(phone.HelloFor(Intents.Connect));
        var hello = (await phone.ReadAsync()).As<Hello>()!;
        Assert.False(hello.Paired);
        var error = (await phone.ReadAsync()).As<ErrorMessage>()!;
        Assert.Equal(ErrorCodes.NotPaired, error.Code);
    }

    [Fact]
    public async Task PairingIsRefusedOutsidePairingMode()
    {
        using var phoneIdentity = DeviceIdentity.Create("phone-3");
        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        await phone.SendAsync(phone.HelloFor(Intents.Pair));
        await phone.ReadAsync(); // hello
        var error = (await phone.ReadAsync()).As<ErrorMessage>()!;
        Assert.Equal(ErrorCodes.NotInPairingMode, error.Code);
        Assert.Empty(_store.All);
    }

    [Fact]
    public async Task WrongRevealFailsPairing()
    {
        _server.StartPairingMode();
        using var phoneIdentity = DeviceIdentity.Create("phone-4");
        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        await phone.StartPairingAsync(overrideNonceForReveal: PairingMath.NewNonce());
        var error = (await phone.ReadAsync()).As<ErrorMessage>()!;
        Assert.Equal(ErrorCodes.PairingFailed, error.Code);
        Assert.Empty(_store.All);
    }

    [Fact]
    public async Task PcRejectionIsSentToThePhone()
    {
        var requestSeen = new TaskCompletionSource<PairingRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.PairingRequested += r => requestSeen.TrySetResult(r);
        _server.StartPairingMode();
        using var phoneIdentity = DeviceIdentity.Create("phone-5");
        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        await phone.StartPairingAsync();
        (await requestSeen.Task.WaitAsync(TimeSpan.FromSeconds(5))).Reject();
        Assert.False((await phone.ReadAsync()).As<PairConfirm>()!.Accepted);
        Assert.Empty(_store.All);
    }

    [Fact]
    public async Task PhoneRejectionCancelsThePcRequest()
    {
        var requestSeen = new TaskCompletionSource<PairingRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.PairingRequested += r =>
        {
            r.Cancelled += reason => cancelled.TrySetResult(reason);
            requestSeen.TrySetResult(r);
        };
        _server.StartPairingMode();
        using var phoneIdentity = DeviceIdentity.Create("phone-6");
        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        await phone.StartPairingAsync();
        await requestSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await phone.SendAsync(new PairConfirm(false));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(_store.All);
    }

    [Fact]
    public async Task UnpairTellsThePhoneAndForgetsIt()
    {
        using var phoneIdentity = DeviceIdentity.Create("phone-7");
        var (phone, session) = await PairAsync(phoneIdentity);
        await using var _ = phone;
        await _server.UnpairAsync("phone-7");
        await phone.ReadUntilAsync<Unpair>();
        Assert.Empty(_store.All);
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task DiscoveryAnswersOnlyKnownPhonesOrPairingProbes()
    {
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var target = new IPEndPoint(IPAddress.Loopback, _server.DiscoveryPort!.Value);

        async Task<DiscoverAnnounce?> Probe(string deviceId, bool pairing)
        {
            var probe = JsonSerializer.SerializeToUtf8Bytes(new DiscoverProbe { DeviceId = deviceId, DeviceName = "x", Pairing = pairing }, MessageSerializer.Options);
            await udp.SendAsync(probe, target);
            using var cts = new CancellationTokenSource(700);
            try
            {
                var result = await udp.ReceiveAsync(cts.Token);
                return JsonSerializer.Deserialize<DiscoverAnnounce>(result.Buffer, MessageSerializer.Options);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
        }

        Assert.Null(await Probe("nobody", pairing: false));
        Assert.Null(await Probe("nobody", pairing: true)); // not in pairing mode

        _server.StartPairingMode();
        var announce = await Probe("nobody", pairing: true);
        Assert.NotNull(announce);
        Assert.Equal("pc-under-test", announce.DeviceId);
        Assert.Equal(_server.TcpPort, announce.Port);
        Assert.True(announce.Pairing);
        _server.StopPairingMode();

        _store.AddOrUpdate(new PairedPhone { DeviceId = "known", DeviceName = "Known", Fingerprint = Convert.ToBase64String(new byte[32]) });
        Assert.NotNull(await Probe("known", pairing: false));
    }

    [Fact]
    public async Task AutoAcceptServerPairsWithoutUi()
    {
        await _server.DisposeAsync();
        _server = CreateServer(autoAccept: true);
        var paired = new TaskCompletionSource<PairedPhone>(TaskCreationOptions.RunContinuationsAsynchronously);
        _server.PhonePaired += p => paired.TrySetResult(p);
        _server.StartPairingMode();
        using var phoneIdentity = DeviceIdentity.Create("phone-8");
        await using var phone = await FakePhone.ConnectAsync(_server.TcpPort, phoneIdentity);
        await phone.StartPairingAsync();
        await phone.SendAsync(new PairConfirm(true));
        Assert.True((await phone.ReadAsync()).As<PairConfirm>()!.Accepted);
        Assert.Equal("phone-8", (await paired.Task.WaitAsync(TimeSpan.FromSeconds(5))).DeviceId);
        Assert.NotNull(_store.FindByDeviceId("phone-8"));
    }
}
