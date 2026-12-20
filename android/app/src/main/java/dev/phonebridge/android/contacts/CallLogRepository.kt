package dev.phonebridge.android.contacts

import android.Manifest
import android.content.Context
import android.provider.CallLog
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.protocol.CallLogEntry

class CallLogRepository(private val context: Context, private val contacts: ContactsRepository) {
    fun recent(limit: Int): List<CallLogEntry> {
        if (!Permissions.has(context, Manifest.permission.READ_CALL_LOG)) throw SecurityException("READ_CALL_LOG not granted")
        val capped = limit.coerceIn(1, 500)
        val uri = CallLog.Calls.CONTENT_URI.buildUpon().appendQueryParameter(CallLog.Calls.LIMIT_PARAM_KEY, capped.toString()).build()
        val projection = arrayOf(CallLog.Calls._ID, CallLog.Calls.NUMBER, CallLog.Calls.CACHED_NAME, CallLog.Calls.TYPE, CallLog.Calls.DATE, CallLog.Calls.DURATION)
        val entries = mutableListOf<CallLogEntry>()
        context.contentResolver.query(uri, projection, null, null, "${CallLog.Calls.DATE} DESC")?.use { c ->
            while (c.moveToNext() && entries.size < capped) {
                val number = c.getString(1)?.takeIf { it.isNotBlank() }
                entries += CallLogEntry(
                    id = c.getLong(0).toString(),
                    number = number,
                    name = c.getString(2)?.takeIf { it.isNotBlank() } ?: contacts.nameFor(number),
                    type = typeName(c.getInt(3)),
                    date = c.getLong(4),
                    duration = c.getLong(5),
                )
            }
        }
        return entries
    }

    private fun typeName(type: Int) = when (type) {
        CallLog.Calls.INCOMING_TYPE, CallLog.Calls.ANSWERED_EXTERNALLY_TYPE -> "incoming"
        CallLog.Calls.OUTGOING_TYPE -> "outgoing"
        CallLog.Calls.MISSED_TYPE -> "missed"
        CallLog.Calls.VOICEMAIL_TYPE -> "voicemail"
        CallLog.Calls.REJECTED_TYPE -> "rejected"
        CallLog.Calls.BLOCKED_TYPE -> "blocked"
        else -> "unknown"
    }
}
