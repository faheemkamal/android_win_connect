package dev.phonebridge.android.link

import android.app.Notification
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.PhoneBridgeApp
import dev.phonebridge.android.R
import dev.phonebridge.android.ui.MainActivity
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.launch

/**
 * Foreground service that keeps the phone connected to its PCs while the app is in the
 * background. Type "connectedDevice": it maintains a link to another device on the network.
 */
class BridgeService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val watchers by lazy { ProviderWatchers(this) }

    override fun onCreate() {
        super.onCreate()
        ServiceCompat.startForeground(this, NOTIFICATION_ID, buildNotification("Looking for your PC…"), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        AppGraph.callMonitor.start()
        AppGraph.status.start()
        AppGraph.links.start()
        watchers.start()
        _running.value = true
        scope.launch {
            combine(AppGraph.links.states, AppGraph.pcStore.pcs) { states, pcs -> states to pcs }.collect { (states, pcs) ->
                val connected = pcs.filter { states[it.deviceId] is LinkState.Connected }.map { it.name }
                val text = when {
                    pcs.isEmpty() -> "No PC paired"
                    connected.isNotEmpty() -> "Connected to ${connected.joinToString()}"
                    states.values.all { it is LinkState.WaitingForNetwork } -> "Waiting for Wi-Fi"
                    else -> "Looking for ${pcs.joinToString { it.name }}…"
                }
                getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(text))
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopSelf()
            return START_NOT_STICKY
        }
        // Permissions may have changed since the service started.
        watchers.stop()
        watchers.start()
        AppGraph.status.refresh()
        AppGraph.links.retryNow()
        return START_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        watchers.stop()
        AppGraph.links.stop()
        AppGraph.callMonitor.stop()
        AppGraph.status.stop()
        _running.value = false
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun buildNotification(text: String): Notification {
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        return NotificationCompat.Builder(this, PhoneBridgeApp.CHANNEL_CONNECTION)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("PhoneBridge")
            .setContentText(text)
            .setContentIntent(open)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .build()
    }

    companion object {
        private const val NOTIFICATION_ID = 1
        private const val ACTION_STOP = "dev.phonebridge.android.STOP"
        private val _running = MutableStateFlow(false)
        val running: StateFlow<Boolean> = _running

        fun start(context: Context) {
            ContextCompat.startForegroundService(context, Intent(context, BridgeService::class.java))
        }

        fun stop(context: Context) {
            context.startService(Intent(context, BridgeService::class.java).setAction(ACTION_STOP))
        }
    }
}
