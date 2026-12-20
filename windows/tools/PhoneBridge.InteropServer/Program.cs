// Interop test server: the real C# BridgeServer, driven by a fixed script, so the Kotlin client
// (android/protocol InteropTest) can be checked against it. Used by tools/interop-test.sh.
// Output lines starting with "EVENT " are asserted by the script.
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;
using PhoneBridge.Core.Server;
using PhoneBridge.Core.Util;

int tcpPort = args.Length > 0 ? int.Parse(args[0]) : 0;
int udpPort = args.Length > 1 ? int.Parse(args[1]) : 0;

static void Event(string text)
{
    lock (typeof(Program)) Console.WriteLine("EVENT " + text);
}

using var identity = DeviceIdentity.Create("interop-pc");
var store = new InMemoryPairedPhoneStore();
await using var server = new BridgeServer(identity, store, new BridgeServerOptions
{
    TcpPort = tcpPort,
    UdpPort = udpPort,
    DeviceName = "Interop PC",
    AutoAcceptPairing = true,
    BluetoothAddressProvider = () => "A4:C3:F0:11:22:33",
}, new ConsoleLog("[server] "));

int sessionCount = 0;
var done = new TaskCompletionSource();

server.PairingRequested += r => Event($"CODE={r.Code}");
server.PhonePaired += p => Event($"PAIRED={p.DeviceName}");
server.SessionStarted += session =>
{
    int number = Interlocked.Increment(ref sessionCount);
    Event($"SESSION{number}_START phone={session.Phone.DeviceName} intent={session.Hello.Intent}");
    session.MessageReceived += (_, envelope) =>
    {
        switch (envelope.Body)
        {
            case DeviceStatus status:
                Event($"STATUS battery={status.Battery} sms={status.Permissions?.GetValueOrDefault("sms")}");
                break;
            case CallStateMessage callState:
                Event($"CALLSTATE {string.Join(",", callState.Calls.Select(c => $"{c.State}:{c.Number}:{c.Name}"))}");
                break;
            case SmsReceived sms:
                Event($"SMS from={sms.Message.Address} body={sms.Message.Body}");
                break;
            default:
                Event($"RECV {envelope.Type}");
                break;
        }
    };

    if (number == 1)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300);
                var contacts = await session.RequestAsync<ContactsList>(new ContactsGet());
                Event($"CONTACTS={string.Join("|", contacts.Contacts.Select(c => $"{c.Name}:{c.Numbers.First().Number}"))}");

                await session.RequestAsync<Ack>(new CallDial("+15550001111"));
                Event("DIAL_ACK");

                try
                {
                    await session.RequestAsync<Ack>(new CallAnswer());
                }
                catch (RemoteErrorException e)
                {
                    Event($"ANSWER_ERROR={e.Code}");
                }

                var threads = await session.RequestAsync<SmsThreads>(new SmsThreadsGet(10));
                Event($"THREADS={threads.Threads.Count} first={threads.Threads[0].Names[0]}");

                await session.SendAsync(new NotifDismiss("interop-done"));
                Event("SESSION1_DONE");
            }
            catch (Exception e)
            {
                Event($"SCRIPT_ERROR {e.GetType().Name}: {e.Message}");
            }
        });
    }
    else
    {
        Event($"RECONNECTED paired={store.All.Count}");
        done.TrySetResult();
    }
};
server.SessionEnded += s => Event($"SESSION_END {s.Phone.DeviceName}");

server.Start();
server.StartPairingMode(TimeSpan.FromMinutes(2));
Event($"READY tcp={server.TcpPort} udp={server.DiscoveryPort}");

await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(90)));
await Task.Delay(1500); // let the client finish its unpaired-phone check
Event(done.Task.IsCompleted ? "FINISHED" : "TIMEOUT");
