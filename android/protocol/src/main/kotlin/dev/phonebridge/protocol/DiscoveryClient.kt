package dev.phonebridge.protocol

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.SocketTimeoutException

/** Finds PCs on the local network by UDP probe (docs/PROTOCOL.md §2). */
object DiscoveryClient {
    class Found(val announce: DiscoverAnnounce, val address: InetAddress)

    /**
     * Sends [probe] to every target (broadcast and unicast addresses) a few times and collects
     * answers for up to [listenMs]. Stops early once [stopWhen] matches an answer.
     */
    suspend fun probe(
        probe: DiscoverProbe,
        targets: Collection<InetAddress>,
        port: Int = Protocol.UDP_PORT,
        listenMs: Long = 1_500,
        log: ProtocolLogger = ProtocolLogger.NONE,
        /** Called on the new socket before sending, e.g. to bind it to the Wi-Fi network. */
        prepare: (DatagramSocket) -> Unit = {},
        stopWhen: (Found) -> Boolean = { false },
    ): List<Found> = withContext(Dispatchers.IO) {
        val results = LinkedHashMap<String, Found>()
        DatagramSocket().use { socket ->
            prepare(socket)
            socket.broadcast = true
            socket.soTimeout = 200
            val payload = MessageCodec.encodeProbe(probe)
            val buffer = ByteArray(4096)
            val deadline = System.nanoTime() / 1_000_000 + listenMs
            var sends = 0
            var nextSend = 0L
            while (System.nanoTime() / 1_000_000 < deadline) {
                val now = System.nanoTime() / 1_000_000
                if (sends < 3 && now >= nextSend) {
                    for (target in targets) {
                        try {
                            socket.send(DatagramPacket(payload, payload.size, target, port))
                        } catch (e: Exception) {
                            log.debug("Probe to $target failed: ${e.message}")
                        }
                    }
                    sends++
                    nextSend = now + 400
                }
                val packet = DatagramPacket(buffer, buffer.size)
                try {
                    socket.receive(packet)
                } catch (e: SocketTimeoutException) {
                    continue
                }
                val announce = MessageCodec.decodeAnnounce(packet.data.copyOf(packet.length)) ?: continue
                val found = Found(announce, packet.address)
                if (results.putIfAbsent(announce.deviceId, found) == null && stopWhen(found)) break
            }
        }
        results.values.toList()
    }
}
