package dev.phonebridge.android.link

import android.content.Context
import android.net.ConnectivityManager
import android.net.LinkProperties
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import dev.phonebridge.android.core.AppLog
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import javax.net.SocketFactory

/**
 * Tracks the Wi-Fi (or Ethernet) network the PC is reachable on. Sockets are bound to it so that
 * traffic to the PC does not leak onto mobile data when the Wi-Fi has no internet access.
 */
class NetworkWatcher(context: Context, private val log: AppLog) {
    private val connectivity = context.getSystemService(ConnectivityManager::class.java)

    @Volatile
    var network: Network? = null
        private set

    private val _available = MutableStateFlow(false)
    val available: StateFlow<Boolean> = _available

    private val _changes = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    /** Emits whenever the local network appears, disappears or changes address. */
    val changes: SharedFlow<Unit> = _changes

    init {
        val request = NetworkRequest.Builder()
            .addTransportType(NetworkCapabilities.TRANSPORT_WIFI)
            .addTransportType(NetworkCapabilities.TRANSPORT_ETHERNET)
            .build()
        connectivity.registerNetworkCallback(request, object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                this@NetworkWatcher.network = network
                _available.value = true
                log.info("Local network available")
                _changes.tryEmit(Unit)
            }

            override fun onLost(network: Network) {
                if (this@NetworkWatcher.network == network) {
                    this@NetworkWatcher.network = null
                    _available.value = false
                    log.info("Local network lost")
                }
                _changes.tryEmit(Unit)
            }

            override fun onLinkPropertiesChanged(network: Network, linkProperties: LinkProperties) {
                _changes.tryEmit(Unit)
            }
        })
    }

    fun socketFactory(): SocketFactory = network?.socketFactory ?: SocketFactory.getDefault()

    fun bind(socket: DatagramSocket) {
        try {
            network?.bindSocket(socket)
        } catch (e: Exception) {
            log.debug("Could not bind discovery socket: ${e.message}")
        }
    }

    /** Limited broadcast plus the directed broadcast of each IPv4 subnet on the local network. */
    fun broadcastTargets(): List<InetAddress> {
        val targets = mutableListOf<InetAddress>(InetAddress.getByName("255.255.255.255"))
        val properties = network?.let { connectivity.getLinkProperties(it) } ?: return targets
        for (linkAddress in properties.linkAddresses) {
            val address = linkAddress.address as? Inet4Address ?: continue
            val prefix = linkAddress.prefixLength
            if (prefix !in 8..30) continue
            val ip = address.address.fold(0) { acc, b -> (acc shl 8) or (b.toInt() and 0xFF) }
            val mask = -1 shl (32 - prefix)
            val broadcast = ip or mask.inv()
            targets += InetAddress.getByAddress(byteArrayOf((broadcast ushr 24).toByte(), (broadcast ushr 16).toByte(), (broadcast ushr 8).toByte(), broadcast.toByte()))
        }
        return targets.distinct()
    }

    /** This phone's IPv4 address on the local network, for display. */
    fun localAddress(): String? {
        val properties = network?.let { connectivity.getLinkProperties(it) } ?: return null
        return properties.linkAddresses.mapNotNull { it.address as? Inet4Address }.firstOrNull()?.hostAddress
    }
}
