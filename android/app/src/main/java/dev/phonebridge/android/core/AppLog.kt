package dev.phonebridge.android.core

import android.util.Log
import dev.phonebridge.protocol.ProtocolLogger
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** Logs to Logcat and keeps the last lines in memory for the in-app log view. */
class AppLog : ProtocolLogger {
    private val format = SimpleDateFormat("HH:mm:ss", Locale.US)
    private val lines = ArrayDeque<String>()
    private val _recent = MutableStateFlow<List<String>>(emptyList())
    val recent: StateFlow<List<String>> = _recent

    override fun log(level: ProtocolLogger.Level, message: String, error: Throwable?) {
        when (level) {
            ProtocolLogger.Level.DEBUG -> Log.d(TAG, message, error)
            ProtocolLogger.Level.INFO -> Log.i(TAG, message, error)
            ProtocolLogger.Level.WARN -> Log.w(TAG, message, error)
            ProtocolLogger.Level.ERROR -> Log.e(TAG, message, error)
        }
        if (level == ProtocolLogger.Level.DEBUG) return
        val line = "${format.format(Date())} ${level.name.first()} $message${error?.let { " (${it.javaClass.simpleName}: ${it.message})" } ?: ""}"
        synchronized(lines) {
            lines.addLast(line)
            while (lines.size > MAX_LINES) lines.removeFirst()
            _recent.value = lines.toList()
        }
    }

    companion object {
        const val TAG = "PhoneBridge"
        private const val MAX_LINES = 300
    }
}
