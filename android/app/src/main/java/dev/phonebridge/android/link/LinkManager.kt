package dev.phonebridge.android.link

import android.Manifest
import android.app.NotificationManager
import android.app.PendingIntent
import android.bluetooth.BluetoothManager
import android.content.Context
import android.content.Intent
import android.os.Build
import android.provider.Settings
import android.util.Base64
import androidx.core.app.NotificationCompat
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.BuildConfig
import dev.phonebridge.android.PhoneBridgeApp
import dev.phonebridge.android.R
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.android.core.PairedPc
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.android.ui.MainActivity
import dev.phonebridge.protocol.BridgeClient
import dev.phonebridge.protocol.BridgeConnectException
import dev.phonebridge.protocol.CallStateMessage
import dev.phonebridge.protocol.DiscoverProbe
import dev.phonebridge.protocol.DiscoveryClient
import dev.phonebridge.protocol.Envelope
import dev.phonebridge.protocol.Hello
import dev.phonebridge.protocol.Message
import dev.phonebridge.protocol.PcSession
import dev.phonebridge.protocol.Platforms
import dev.phonebridge.protocol.Unpair
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.ConcurrentHashMap

sealed interface LinkState {
    data object WaitingForNetwork : LinkState
    data object Searching : LinkState
    data class Connected(val address: String?) : LinkState
}

/**
 * Keeps a session open to every paired PC while [BridgeService] runs: tries the last known
 * address, falls back to discovery, reconnects with backoff, and wakes up immediately when the
 * Wi-Fi network changes. Also fans phone events (calls, SMS, notifications, status) out to all
 * connected PCs, preserving order per PC.
 */
class LinkManager(private val context: Context, private val log: AppLog) {
    val net by lazy { NetworkWatcher(context, log) }

    /** Parent of all sessions; lives as long as the process. */
    val sessionScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)

    private var runScope: CoroutineScope? = null
    private val links = ConcurrentHashMap<String, PcLink>()
    private val pendingAdopt = ConcurrentHashMap<String, PcSession>()
    private val router = RequestRouter(log)
    private val kick = MutableSharedFlow<Unit>(extraBufferCapacity = 1)
    private val _states = MutableStateFlow<Map<String, LinkState>>(emptyMap())
    val states: StateFlow<Map<String, LinkState>> = _states

    val hasSessions: Boolean get() = links.values.any { it.session != null }
    val isRunning: Boolean get() = runScope != null

    fun launch(block: suspend CoroutineScope.() -> Unit): Job = sessionScope.launch(block = block)

    @Synchronized
    fun start() {
        if (runScope != null) return
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        runScope = scope
        scope.launch { net.changes.collect { kick.tryEmit(Unit) } }
        scope.launch { AppGraph.pcStore.pcs.collect { reconcile(scope, it) } }
        scope.launch { AppGraph.callMonitor.calls.collect { broadcast(CallStateMessage(it)) } }
        scope.launch { AppGraph.callMonitor.ended.collect { broadcast(it) } }
        scope.launch { AppGraph.status.status.collect { broadcast(it) } }
        log.info("Link manager started")
    }

    @Synchronized
    fun stop() {
        runScope?.cancel()
        runScope = null
        links.values.forEach { it.stop() }
        links.clear()
        pendingAdopt.values.forEach { it.close() }
        pendingAdopt.clear()
        _states.value = emptyMap()
        log.info("Link manager stopped")
    }

    /** Hands over the live session from a fresh pairing so no second handshake is needed. */
    fun adopt(pc: PairedPc, session: PcSession) {
        pendingAdopt.put(pc.deviceId, session)?.close()
        kick.tryEmit(Unit)
    }

    fun retryNow() {
        kick.tryEmit(Unit)
    }

    /** Sends to every connected PC, in order. */
    fun broadcast(message: Message) {
        links.values.forEach { it.enqueue { message } }
    }

    /** Like [broadcast], but tells the builder whether this PC still needs the app icon. */
    fun broadcastWithIcon(packageName: String, build: (includeIcon: Boolean) -> Message) {
        links.values.forEach { link -> link.enqueue { build(link.iconsSent.add(packageName)) } }
    }

    fun forget(deviceId: String) {
        links[deviceId]?.session?.let { session ->
            launch {
                runCatching { session.send(Unpair) }
                session.close()
            }
        }
        AppGraph.pcStore.remove(deviceId)
    }

    fun buildHello(): Hello = Hello(
        deviceId = AppGraph.identityStore.identity.deviceId,
        deviceName = deviceName(),
        platform = Platforms.ANDROID,
        appVersion = BuildConfig.VERSION_NAME,
        model = "${Build.MANUFACTURER} ${Build.MODEL}",
        osVersion = Build.VERSION.RELEASE,
        bluetoothName = bluetoothName(),
        features = listOf("calls", "sms", "notifications", "contacts", "calllog", "status"),
    )

    fun deviceName(): String =
        Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME)?.takeIf { it.isNotBlank() } ?: Build.MODEL

    private fun bluetoothName(): String? = try {
        if (Permissions.hasAll(context, Permissions.BLUETOOTH)) context.getSystemService(BluetoothManager::class.java)?.adapter?.name else null
    } catch (e: SecurityException) {
        null
    }

    private fun reconcile(scope: CoroutineScope, pcs: List<PairedPc>) {
        val ids = pcs.map { it.deviceId }.toSet()
        for ((id, link) in links) {
            if (id !in ids) {
                link.stop()
                links.remove(id)
                setState(id, null)
            }
        }
        for (pc in pcs) links.computeIfAbsent(pc.deviceId) { PcLink(it, scope) }
    }

    private fun setState(deviceId: String, state: LinkState?) {
        _states.update { if (state == null) it - deviceId else it + (deviceId to state) }
    }

    private inner class PcLink(val deviceId: String, scope: CoroutineScope) {
        @Volatile
        var session: PcSession? = null
        val iconsSent: MutableSet<String> = ConcurrentHashMap.newKeySet()

        @Volatile
        private var outbox: Channel<() -> Message>? = null
        private val job = scope.launch { run() }

        fun stop() {
            job.cancel()
            session?.close()
        }

        fun enqueue(build: () -> Message) {
            outbox?.trySend(build)
        }

        private suspend fun run() {
            var attempt = 0
            while (currentCoroutineContextActive()) {
                val pc = AppGraph.pcStore.find(deviceId) ?: return
                val adopted = pendingAdopt.remove(deviceId)
                if (adopted == null && !net.available.value) {
                    setState(deviceId, LinkState.WaitingForNetwork)
                    kick.first()
                    continue
                }
                setState(deviceId, LinkState.Searching)
                val connected = adopted ?: tryConnect(pc)
                if (connected == null) {
                    attempt++
                    val wait = BACKOFF_MS[minOf(attempt, BACKOFF_MS.size) - 1]
                    withTimeoutOrNull(wait) { kick.first() }
                    continue
                }
                attempt = 0
                runSession(pc, connected)
                session = null
                outbox?.close()
                outbox = null
                iconsSent.clear()
                setState(deviceId, LinkState.Searching)
                delay(1_000)
            }
        }

        private suspend fun runSession(pc: PairedPc, s: PcSession) {
            session = s
            setState(deviceId, LinkState.Connected(s.remoteAddress))
            log.info("Connected to ${s.pc.deviceName} at ${s.remoteAddress}")
            AppGraph.pcStore.update(deviceId) {
                it.copy(
                    name = s.pc.deviceName,
                    lastAddress = s.remoteAddress ?: it.lastAddress,
                    bluetoothAddress = s.pc.hello.bluetoothAddress ?: it.bluetoothAddress,
                )
            }
            val box = Channel<() -> Message>(capacity = 512, onBufferOverflow = BufferOverflow.DROP_OLDEST)
            outbox = box
            sessionScope.launch {
                for (build in box) {
                    try {
                        s.send(build())
                    } catch (e: Exception) {
                        break
                    }
                }
            }
            s.start { session, envelope -> onMessage(pc, session, envelope) }
            AppGraph.status.refresh()
            enqueue { AppGraph.status.status.value }
            enqueue { CallStateMessage(AppGraph.callMonitor.calls.value) }
            s.closed.await()
            log.info("Disconnected from ${pc.name}")
        }

        private suspend fun currentCoroutineContextActive() = kotlin.coroutines.coroutineContext.isActive
    }

    private fun onMessage(pc: PairedPc, session: PcSession, envelope: Envelope) {
        if (envelope.body == Unpair) {
            log.warn("${pc.name} removed this phone")
            AppGraph.pcStore.remove(pc.deviceId)
            session.close()
            alert("${pc.name} removed this phone", "Pair again from the PhoneBridge app if you want to reconnect.")
            return
        }
        router.handle(sessionScope, session, envelope)
    }

    private suspend fun tryConnect(pc: PairedPc): PcSession? {
        val client = BridgeClient(AppGraph.identityStore.identity, log) { net.socketFactory() }
        val hello = buildHello()
        pc.lastAddress?.let { address ->
            try {
                return client.connect(address, pc.lastPort, pc.fingerprintBytes, hello, sessionScope)
            } catch (e: BridgeConnectException.NotPaired) {
                onForgottenByPc(pc)
                return null
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                log.debug("Last address $address failed: ${e.message}")
            }
        }
        val probe = DiscoverProbe(deviceId = AppGraph.identityStore.identity.deviceId, deviceName = deviceName(), pairing = false)
        val targets = net.broadcastTargets() + listOfNotNull(pc.lastAddress?.let { runCatching { java.net.InetAddress.getByName(it) }.getOrNull() })
        val found = DiscoveryClient.probe(probe, targets, log = log, prepare = net::bind, stopWhen = { it.announce.deviceId == pc.deviceId })
            .firstOrNull { it.announce.deviceId == pc.deviceId } ?: return null
        val address = found.address.hostAddress ?: return null
        return try {
            client.connect(address, found.announce.port, pc.fingerprintBytes, hello, sessionScope).also {
                AppGraph.pcStore.update(pc.deviceId) { p -> p.copy(lastAddress = address, lastPort = found.announce.port) }
            }
        } catch (e: BridgeConnectException.NotPaired) {
            onForgottenByPc(pc)
            null
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            log.warn("Could not connect to ${pc.name} at $address: ${e.message}")
            null
        }
    }

    private fun onForgottenByPc(pc: PairedPc) {
        log.warn("${pc.name} no longer has this phone paired")
        AppGraph.pcStore.remove(pc.deviceId)
        alert("${pc.name} forgot this phone", "Open PhoneBridge on both devices and pair again.")
    }

    private fun alert(title: String, text: String) {
        if (Build.VERSION.SDK_INT >= 33 && !Permissions.has(context, Manifest.permission.POST_NOTIFICATIONS)) return
        val open = PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val notification = NotificationCompat.Builder(context, PhoneBridgeApp.CHANNEL_ALERTS)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(title)
            .setContentText(text)
            .setContentIntent(open)
            .setAutoCancel(true)
            .build()
        context.getSystemService(NotificationManager::class.java).notify(title.hashCode(), notification)
    }

    private companion object {
        val BACKOFF_MS = longArrayOf(2_000, 4_000, 8_000, 15_000, 30_000, 60_000)
    }
}

internal fun ByteArray.toBase64NoWrap(): String = Base64.encodeToString(this, Base64.NO_WRAP)
