package dev.phonebridge.protocol

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.net.InetAddress

/**
 * Talks to the real C# server (windows/tools/PhoneBridge.InteropServer). Run by
 * tools/interop-test.sh, which starts the server and sets PHONEBRIDGE_INTEROP_PORT and
 * PHONEBRIDGE_INTEROP_UDP. Skipped otherwise.
 */
class InteropTest {
    private val tcpPort = System.getenv("PHONEBRIDGE_INTEROP_PORT")?.toIntOrNull()
    private val udpPort = System.getenv("PHONEBRIDGE_INTEROP_UDP")?.toIntOrNull()

    private fun hello(identity: DeviceIdentity) = Hello(
        deviceId = identity.deviceId,
        deviceName = "Kotlin Phone",
        platform = Platforms.ANDROID,
        appVersion = "interop",
        model = "JVM",
        bluetoothName = "Kotlin Phone BT",
        features = listOf("calls", "sms"),
    )

    @Test
    fun fullFlowAgainstTheCSharpServer() = runBlocking {
        assumeTrue("Set PHONEBRIDGE_INTEROP_PORT to run", tcpPort != null && udpPort != null)
        val log = ProtocolLogger { level, message, error -> println("[client] $level $message ${error ?: ""}") }
        val identity = DeviceIdentity.generate("kotlin-phone")
        val client = BridgeClient(identity, log)
        val loopback = InetAddress.getByName("127.0.0.1")
        // Sessions live in a long-lived scope (the service scope in the app), never in a block that
        // waits for its children such as withTimeout.
        val sessionScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

        // 1. Discovery: the PC is in pairing mode, so it answers a pairing probe.
        val found = DiscoveryClient.probe(
            DiscoverProbe(deviceId = identity.deviceId, deviceName = "Kotlin Phone", pairing = true),
            listOf(loopback), port = udpPort!!, log = log,
        )
        assertEquals("Interop PC", found.single().announce.deviceName)
        assertEquals(tcpPort, found.single().announce.port)
        assertTrue(found.single().announce.pairing)

        // 2. Pairing.
        val session = withTimeout(30_000) {
            client.pair("127.0.0.1", tcpPort!!, hello(identity), sessionScope) { prompt ->
                println("EVENT CLIENT_CODE=${prompt.code}")
                true
            }
        }
        assertEquals("Interop PC", session.pc.deviceName)
        assertEquals("A4:C3:F0:11:22:33", session.pc.hello.bluetoothAddress)
        val pinned = session.pc.fingerprint

        // 3. Session traffic in both directions.
        val finished = CompletableDeferred<Unit>()
        session.start { s, envelope ->
            val id = envelope.id
            when (envelope.body) {
                ContactsGet -> s.reply(id!!, ContactsList(listOf(Contact("1", "Alice", listOf(ContactPhone("+15551234567", "Mobile"))))))
                is CallDial -> s.reply(id!!, Ack)
                is CallAnswer -> s.replyError(id!!, ErrorCodes.NO_CALL, "Nothing is ringing")
                is SmsThreadsGet -> s.reply(id!!, SmsThreads(listOf(SmsThread(threadId = 42, addresses = listOf("+1555"), names = listOf("Bob \uD83D\uDE00")))))
                is NotifDismiss -> finished.complete(Unit)
                else -> println("[client] unexpected ${envelope.type}")
            }
        }
        session.send(DeviceStatus(battery = 77, charging = true, permissions = mapOf("sms" to true)))
        session.send(CallStateMessage(listOf(CallInfo("c1", CallStates.RINGING, CallDirections.INCOMING, "+15551234567", "Alice", startedAt = 1))))
        session.send(SmsReceived(SmsMessage("sms:1", 42, "+15551234567", "Hello from Kotlin \u00e9\u00e8", 1, "inbox", false), "Alice"))
        withTimeout(20_000) { finished.await() }
        session.close()

        // 4. Reconnect with the pinned fingerprint.
        val again = withTimeout(10_000) {
            client.connect("127.0.0.1", tcpPort!!, pinned, hello(identity), sessionScope)
        }
        assertEquals("Interop PC", again.pc.deviceName)
        again.start { _, _ -> }
        kotlinx.coroutines.delay(500)
        again.close()

        // 5. A phone the PC has never paired is refused.
        val stranger = BridgeClient(DeviceIdentity.generate("stranger"), log)
        assertThrows(BridgeConnectException.NotPaired::class.java) {
            runBlocking { stranger.connect("127.0.0.1", tcpPort!!, pinned, hello(DeviceIdentity.generate("s2")), sessionScope) }
        }
        sessionScope.cancel()
        println("EVENT CLIENT_DONE")
    }
}
