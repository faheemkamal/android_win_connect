package dev.phonebridge.android.link

import android.content.Context
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.android.core.AppPrefs
import dev.phonebridge.android.core.PairedPc
import dev.phonebridge.protocol.BridgeClient
import dev.phonebridge.protocol.BridgeConnectException
import dev.phonebridge.protocol.DiscoverProbe
import dev.phonebridge.protocol.DiscoveryClient
import dev.phonebridge.protocol.Protocol
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import java.net.ConnectException
import java.net.SocketTimeoutException

data class FoundPc(val deviceId: String, val name: String, val address: String, val port: Int)

sealed interface PairingState {
    data object Idle : PairingState
    data class Searching(val found: List<FoundPc>) : PairingState
    data class Connecting(val name: String) : PairingState
    data class Confirm(val code: String, val pcName: String) : PairingState
    data class Done(val pcName: String) : PairingState
    data class Failed(val message: String) : PairingState
}

/** Drives the pairing screen: find PCs in pairing mode, connect, compare codes, hand over the session. */
class PairingController(private val context: Context, private val log: AppLog) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val _state = MutableStateFlow<PairingState>(PairingState.Idle)
    val state: StateFlow<PairingState> = _state
    private var searchJob: Job? = null
    private var pairJob: Job? = null

    @Volatile
    private var decision: CompletableDeferred<Boolean>? = null

    fun startSearch() {
        cancel()
        _state.value = PairingState.Searching(emptyList())
        val net = AppGraph.links.net
        searchJob = scope.launch {
            while (isActive) {
                val probe = DiscoverProbe(deviceId = AppGraph.identityStore.identity.deviceId, deviceName = AppGraph.links.deviceName(), pairing = true)
                val found = try {
                    DiscoveryClient.probe(probe, net.broadcastTargets(), log = log, prepare = net::bind)
                        .filter { it.announce.pairing }
                        .map { FoundPc(it.announce.deviceId, it.announce.deviceName, it.address.hostAddress ?: "", it.announce.port) }
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    log.warn("Discovery failed", e)
                    emptyList()
                }
                if (_state.value is PairingState.Searching) _state.value = PairingState.Searching(found)
                delay(1_500)
            }
        }
    }

    fun pair(pc: FoundPc) = run(pc.address, pc.port, pc.name)

    /** Manual entry: "192.168.1.20" or "192.168.1.20:48170". */
    fun pairManual(input: String) {
        val trimmed = input.trim()
        val host = trimmed.substringBefore(':')
        val port = trimmed.substringAfter(':', "").toIntOrNull() ?: Protocol.TCP_PORT
        if (host.isEmpty()) {
            _state.value = PairingState.Failed("Enter the PC's IP address, for example 192.168.1.20")
            return
        }
        run(host, port, host)
    }

    fun confirm(accepted: Boolean) {
        decision?.complete(accepted)
    }

    fun cancel() {
        searchJob?.cancel()
        searchJob = null
        decision?.complete(false)
        pairJob?.cancel()
        pairJob = null
        _state.value = PairingState.Idle
    }

    private fun run(host: String, port: Int, label: String) {
        searchJob?.cancel()
        pairJob?.cancel()
        _state.value = PairingState.Connecting(label)
        pairJob = scope.launch {
            try {
                val net = AppGraph.links.net
                val client = BridgeClient(AppGraph.identityStore.identity, log) { net.socketFactory() }
                val session = client.pair(host, port, AppGraph.links.buildHello(), AppGraph.links.sessionScope) { prompt ->
                    val pending = CompletableDeferred<Boolean>()
                    decision = pending
                    _state.value = PairingState.Confirm(prompt.formattedCode, prompt.pcName)
                    try {
                        pending.await()
                    } finally {
                        decision = null
                    }
                }
                val pc = PairedPc(
                    deviceId = session.pc.deviceId,
                    name = session.pc.deviceName,
                    fingerprint = session.pc.fingerprint.toBase64NoWrap(),
                    lastAddress = host,
                    lastPort = port,
                    bluetoothAddress = session.pc.hello.bluetoothAddress,
                )
                // Hand the live session over before saving the PC, so the link that saving
                // creates picks it up instead of opening a second connection.
                AppGraph.links.adopt(pc, session)
                AppGraph.pcStore.addOrUpdate(pc)
                AppPrefs(context).serviceEnabled = true
                BridgeService.start(context)
                log.info("Paired with ${pc.name}")
                _state.value = PairingState.Done(pc.name)
            } catch (e: CancellationException) {
                throw e
            } catch (e: BridgeConnectException.NotInPairingMode) {
                _state.value = PairingState.Failed("The PC is not ready to pair. In PhoneBridge on the PC, click \"Add phone\", then try again.")
            } catch (e: BridgeConnectException.PairingRejected) {
                _state.value = PairingState.Failed(if (e.byPc) "Pairing was declined on the PC." else "Pairing cancelled.")
            } catch (e: ConnectException) {
                _state.value = PairingState.Failed("Could not reach $label. Check that the PC app is running and both devices are on the same Wi-Fi.")
            } catch (e: SocketTimeoutException) {
                _state.value = PairingState.Failed("$label did not answer in time. Check the Windows firewall and that both devices are on the same Wi-Fi.")
            } catch (e: Exception) {
                log.warn("Pairing failed", e)
                _state.value = PairingState.Failed("Pairing failed: ${e.message ?: e.javaClass.simpleName}")
            }
        }
    }
}
