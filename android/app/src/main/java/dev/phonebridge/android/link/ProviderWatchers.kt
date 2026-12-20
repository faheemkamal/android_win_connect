package dev.phonebridge.android.link

import android.Manifest
import android.content.Context
import android.database.ContentObserver
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.provider.CallLog
import android.provider.Telephony
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.protocol.CallLogChanged
import dev.phonebridge.protocol.SmsChanged
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay

/**
 * Watches the SMS and call-log providers and tells connected PCs to refresh. Changes come in
 * bursts (one SMS touches several rows), so notifications are debounced.
 */
class ProviderWatchers(private val context: Context) {
    private val handler = Handler(Looper.getMainLooper())
    private val observers = mutableListOf<ContentObserver>()

    fun start() {
        if (observers.isNotEmpty()) return
        if (Permissions.has(context, Manifest.permission.READ_SMS)) {
            register(Telephony.Sms.CONTENT_URI, 1_000) {
                AppGraph.links.broadcast(SmsChanged(AppGraph.sms.newestThreadId()))
            }
        }
        if (Permissions.has(context, Manifest.permission.READ_CALL_LOG)) {
            register(CallLog.Calls.CONTENT_URI, 1_500) {
                AppGraph.links.broadcast(CallLogChanged)
            }
        }
    }

    fun stop() {
        observers.forEach { runCatching { context.contentResolver.unregisterContentObserver(it) } }
        observers.clear()
    }

    private fun register(uri: Uri, debounceMs: Long, onChange: suspend () -> Unit) {
        val observer = object : ContentObserver(handler) {
            private var pending: Job? = null
            override fun onChange(selfChange: Boolean) {
                if (!AppGraph.links.hasSessions) return
                pending?.cancel()
                pending = AppGraph.links.launch {
                    delay(debounceMs)
                    onChange()
                }
            }
        }
        try {
            context.contentResolver.registerContentObserver(uri, true, observer)
            observers += observer
        } catch (e: SecurityException) {
            // Permission revoked in the meantime; the next service start retries.
        }
    }
}
