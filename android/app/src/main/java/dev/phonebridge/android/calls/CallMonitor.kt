package dev.phonebridge.android.calls

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Handler
import android.os.HandlerThread
import android.telephony.TelephonyManager
import androidx.core.content.ContextCompat
import dev.phonebridge.android.contacts.ContactsRepository
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.protocol.CallDirections
import dev.phonebridge.protocol.CallEnded
import dev.phonebridge.protocol.CallInfo
import dev.phonebridge.protocol.CallStates
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow

/**
 * Turns the system's phone-state broadcasts into call snapshots for the PC. The incoming number
 * arrives in the broadcast when READ_CALL_LOG is granted; the name and photo come from contacts.
 *
 * The phone-state API reports one state for the whole phone (idle / ringing / off-hook), so
 * call waiting is tracked on a best-effort basis.
 */
class CallMonitor(
    private val context: Context,
    private val contacts: ContactsRepository,
    private val controller: CallController,
    private val log: AppLog,
) {
    private class Tracked(
        val id: String,
        val direction: String,
        var number: String?,
        var name: String? = null,
        var photo: String? = null,
        var state: String,
        val startedAt: Long = System.currentTimeMillis(),
        var connectedAt: Long? = null,
    ) {
        fun toInfo() = CallInfo(id, state, direction, number, name, photo, startedAt, connectedAt)
    }

    private val _calls = MutableStateFlow<List<CallInfo>>(emptyList())
    val calls: StateFlow<List<CallInfo>> = _calls

    private val _ended = MutableSharedFlow<CallEnded>(extraBufferCapacity = 8)
    val ended: SharedFlow<CallEnded> = _ended

    private val tracked = mutableListOf<Tracked>()
    private var counter = 0
    private var thread: HandlerThread? = null
    private var receiver: BroadcastReceiver? = null

    fun start() {
        if (receiver != null) return
        val handlerThread = HandlerThread("calls").also { it.start() }
        thread = handlerThread
        receiver = object : BroadcastReceiver() {
            override fun onReceive(ctx: Context, intent: Intent) = onPhoneState(intent)
        }
        ContextCompat.registerReceiver(
            context, receiver, IntentFilter(TelephonyManager.ACTION_PHONE_STATE_CHANGED), null,
            Handler(handlerThread.looper), ContextCompat.RECEIVER_EXPORTED,
        )
        log.info("Call monitor started")
    }

    fun stop() {
        receiver?.let { runCatching { context.unregisterReceiver(it) } }
        receiver = null
        thread?.quitSafely()
        thread = null
    }

    @Suppress("DEPRECATION")
    private fun onPhoneState(intent: Intent) {
        val state = intent.getStringExtra(TelephonyManager.EXTRA_STATE) ?: return
        val number = intent.getStringExtra(TelephonyManager.EXTRA_INCOMING_NUMBER)?.takeIf { it.isNotBlank() }
        when (state) {
            TelephonyManager.EXTRA_STATE_RINGING -> onRinging(number)
            TelephonyManager.EXTRA_STATE_OFFHOOK -> onOffHook(number)
            TelephonyManager.EXTRA_STATE_IDLE -> onIdle()
        }
        publish()
    }

    private fun onRinging(number: String?) {
        val ringing = tracked.firstOrNull { it.state == CallStates.RINGING }
        if (ringing != null) {
            // The broadcast often comes twice: first without the number, then with it.
            if (ringing.number == null && number != null) identify(ringing, number)
            return
        }
        val call = Tracked(nextId(), CallDirections.INCOMING, null, state = CallStates.RINGING)
        if (number != null) identify(call, number)
        tracked += call
        log.info("Incoming call ${call.number ?: "(number hidden)"}")
    }

    private fun onOffHook(number: String?) {
        val ringing = tracked.firstOrNull { it.state == CallStates.RINGING }
        when {
            ringing != null -> {
                // Answered. If another call was active, the usual outcome is that it was put on hold.
                tracked.filter { it !== ringing && it.state == CallStates.ACTIVE }.forEach { it.state = CallStates.HOLDING }
                ringing.state = CallStates.ACTIVE
                ringing.connectedAt = System.currentTimeMillis()
                if (ringing.number == null && number != null) identify(ringing, number)
            }
            tracked.isEmpty() -> {
                val dialed = controller.takePendingDial() ?: number
                val call = Tracked(nextId(), CallDirections.OUTGOING, null, state = CallStates.ACTIVE, connectedAt = System.currentTimeMillis())
                if (dialed != null) identify(call, dialed)
                tracked += call
                log.info("Outgoing call ${call.number ?: ""}")
            }
            else -> tracked.firstOrNull { it.number == null }?.let { if (number != null) identify(it, number) }
        }
    }

    private fun onIdle() {
        val now = System.currentTimeMillis()
        for (call in tracked) {
            val missed = call.direction == CallDirections.INCOMING && call.connectedAt == null
            val duration = call.connectedAt?.let { (now - it) / 1000 } ?: 0
            _ended.tryEmit(CallEnded(call.id, call.number, call.name, missed, duration))
            log.info(if (missed) "Missed call ${call.number ?: ""}" else "Call ended after ${duration}s")
        }
        tracked.clear()
    }

    private fun identify(call: Tracked, number: String) {
        call.number = number
        val match = contacts.lookup(number, withPhoto = true)
        call.name = match.name
        call.photo = match.photo
    }

    private fun publish() {
        _calls.value = tracked.map { it.toInfo() }
    }

    private fun nextId() = "c${++counter}-${System.currentTimeMillis() % 100000}"
}
