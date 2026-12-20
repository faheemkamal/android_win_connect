package dev.phonebridge.android.sms

import android.Manifest
import android.app.Activity
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.Uri
import android.os.Build
import android.provider.Telephony
import android.telephony.SmsManager
import androidx.core.content.ContextCompat
import dev.phonebridge.android.contacts.ContactsRepository
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.protocol.SmsMessage
import dev.phonebridge.protocol.SmsSendResult
import dev.phonebridge.protocol.SmsThread
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeoutOrNull
import java.util.concurrent.atomic.AtomicInteger

/**
 * Reads SMS/MMS from the system provider and sends SMS. Android writes messages sent by a
 * non-default SMS app into the provider itself, so they show up in the phone's Messages app too.
 * RCS ("chat") messages live in the Messages app's private storage and are not visible here;
 * they reach the PC as notifications instead.
 */
class SmsRepository(
    private val context: Context,
    private val contacts: ContactsRepository,
    private val log: AppLog,
) {
    private val resolver get() = context.contentResolver
    private val requestCodes = AtomicInteger(1000)

    fun threads(limit: Int): List<SmsThread> {
        requireRead()
        val capped = limit.coerceIn(1, 500)
        return try {
            threadsFromConversations(capped)
        } catch (e: Exception) {
            log.warn("Conversation list query failed; falling back to scanning messages", e)
            threadsFromMessages(capped)
        }
    }

    /** One row per conversation, including group MMS threads. */
    private fun threadsFromConversations(limit: Int): List<SmsThread> {
        val uri = Uri.parse("content://mms-sms/conversations?simple=true")
        val projection = arrayOf("_id", "date", "message_count", "recipient_ids", "snippet", "read")
        val rows = mutableListOf<SmsThread>()
        val unread = unreadCounts()
        val lastFromMe = latestSmsTypes()
        resolver.query(uri, projection, null, null, "date DESC")?.use { c ->
            while (c.moveToNext() && rows.size < limit) {
                val threadId = c.getLong(0)
                val addresses = canonicalAddresses(c.getString(3))
                if (addresses.isEmpty()) continue
                rows += SmsThread(
                    threadId = threadId,
                    addresses = addresses,
                    names = addresses.map { contacts.nameFor(it) },
                    snippet = c.getString(4),
                    date = c.getLong(1),
                    unread = unread[threadId] ?: if (c.getInt(5) == 0) 1 else 0,
                    lastFromMe = lastFromMe[threadId] ?: false,
                    messageCount = c.getInt(2),
                )
            }
        } ?: throw IllegalStateException("conversations provider returned null")
        return rows
    }

    /** Fallback: group recent SMS by thread. Misses MMS-only threads. */
    private fun threadsFromMessages(limit: Int): List<SmsThread> {
        val byThread = LinkedHashMap<Long, SmsThread>()
        val unread = unreadCounts()
        val projection = arrayOf(Telephony.Sms.THREAD_ID, Telephony.Sms.ADDRESS, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.TYPE)
        resolver.query(Telephony.Sms.CONTENT_URI, projection, null, null, "${Telephony.Sms.DATE} DESC")?.use { c ->
            var scanned = 0
            while (c.moveToNext() && byThread.size < limit && scanned++ < 5000) {
                val threadId = c.getLong(0)
                if (threadId in byThread) continue
                val address = c.getString(1) ?: continue
                byThread[threadId] = SmsThread(
                    threadId = threadId,
                    addresses = listOf(address),
                    names = listOf(contacts.nameFor(address)),
                    snippet = c.getString(2),
                    date = c.getLong(3),
                    unread = unread[threadId] ?: 0,
                    lastFromMe = c.getInt(4) != Telephony.Sms.MESSAGE_TYPE_INBOX,
                )
            }
        }
        return byThread.values.toList()
    }

    fun messages(threadId: Long, limit: Int, before: Long?): List<SmsMessage> {
        requireRead()
        val capped = limit.coerceIn(1, 500)
        val result = mutableListOf<SmsMessage>()

        val smsSelection = if (before != null) "${Telephony.Sms.THREAD_ID} = ? AND ${Telephony.Sms.DATE} < ?" else "${Telephony.Sms.THREAD_ID} = ?"
        val smsArgs = if (before != null) arrayOf(threadId.toString(), before.toString()) else arrayOf(threadId.toString())
        val smsProjection = arrayOf(Telephony.Sms._ID, Telephony.Sms.ADDRESS, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.TYPE, Telephony.Sms.READ)
        resolver.query(Telephony.Sms.CONTENT_URI, smsProjection, smsSelection, smsArgs, "${Telephony.Sms.DATE} DESC LIMIT $capped")?.use { c ->
            while (c.moveToNext() && result.size < capped) {
                result += SmsMessage(
                    id = "sms:${c.getLong(0)}",
                    threadId = threadId,
                    address = c.getString(1),
                    body = c.getString(2),
                    date = c.getLong(3),
                    box = smsBox(c.getInt(4)),
                    read = c.getInt(5) == 1,
                    kind = "sms",
                )
            }
        }

        // MMS dates are in seconds.
        val mmsSelection = if (before != null) "${Telephony.Mms.THREAD_ID} = ? AND ${Telephony.Mms.DATE} < ?" else "${Telephony.Mms.THREAD_ID} = ?"
        val mmsArgs = if (before != null) arrayOf(threadId.toString(), (before / 1000).toString()) else arrayOf(threadId.toString())
        val mmsProjection = arrayOf(Telephony.Mms._ID, Telephony.Mms.DATE, Telephony.Mms.MESSAGE_BOX, Telephony.Mms.READ)
        try {
            resolver.query(Telephony.Mms.CONTENT_URI, mmsProjection, mmsSelection, mmsArgs, "${Telephony.Mms.DATE} DESC LIMIT $capped")?.use { c ->
                var count = 0
                while (c.moveToNext() && count++ < capped) {
                    val id = c.getLong(0)
                    val box = mmsBox(c.getInt(2))
                    val (text, hasAttachment) = mmsParts(id)
                    result += SmsMessage(
                        id = "mms:$id",
                        threadId = threadId,
                        address = mmsAddress(id, incoming = box == "inbox"),
                        body = text,
                        date = c.getLong(1) * 1000,
                        box = box,
                        read = c.getInt(3) == 1,
                        kind = "mms",
                        hasAttachment = hasAttachment,
                    )
                }
            }
        } catch (e: Exception) {
            log.warn("Could not read MMS for thread $threadId", e)
        }

        return result.sortedByDescending { it.date }.take(capped).reversed()
    }

    /** Sends one SMS to each address and waits for the radio's result. */
    suspend fun send(addresses: List<String>, body: String): SmsSendResult {
        if (!Permissions.has(context, Manifest.permission.SEND_SMS)) throw SecurityException("SEND_SMS not granted")
        val targets = addresses.map { it.trim() }.filter { it.isNotEmpty() }.distinct()
        if (targets.isEmpty() || body.isBlank()) return SmsSendResult(false, "Nothing to send")

        @Suppress("DEPRECATION")
        val manager: SmsManager = if (Build.VERSION.SDK_INT >= 31) context.getSystemService(SmsManager::class.java) else SmsManager.getDefault()
        val failures = mutableListOf<String>()
        for (address in targets) {
            val parts = manager.divideMessage(body)
            val action = "$ACTION_SENT.${requestCodes.incrementAndGet()}"
            val results = List(parts.size) { CompletableDeferred<Int>() }
            val receiver = object : BroadcastReceiver() {
                override fun onReceive(ctx: Context, intent: Intent) {
                    val index = intent.getIntExtra(EXTRA_PART, 0)
                    results.getOrNull(index)?.complete(resultCode)
                }
            }
            ContextCompat.registerReceiver(context, receiver, IntentFilter(action), ContextCompat.RECEIVER_NOT_EXPORTED)
            try {
                val sentIntents = ArrayList(parts.indices.map { index ->
                    PendingIntent.getBroadcast(
                        context, requestCodes.incrementAndGet(),
                        Intent(action).setPackage(context.packageName).putExtra(EXTRA_PART, index),
                        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_ONE_SHOT,
                    )
                })
                manager.sendMultipartTextMessage(address, null, parts, sentIntents, null)
                val codes = withTimeoutOrNull(SEND_TIMEOUT_MS) { results.map { it.await() } }
                when {
                    codes == null -> failures += "$address: no answer from the radio"
                    codes.any { it != Activity.RESULT_OK } -> failures += "$address: send failed (code ${codes.first { it != Activity.RESULT_OK }})"
                    else -> log.info("SMS sent to $address (${parts.size} part(s))")
                }
            } finally {
                runCatching { context.unregisterReceiver(receiver) }
            }
        }
        return if (failures.isEmpty()) SmsSendResult(true) else SmsSendResult(false, failures.joinToString("; "))
    }

    fun threadIdFor(address: String): Long? = try {
        resolver.query(
            Telephony.Sms.CONTENT_URI, arrayOf(Telephony.Sms.THREAD_ID),
            "${Telephony.Sms.ADDRESS} = ?", arrayOf(address), "${Telephony.Sms.DATE} DESC LIMIT 1",
        )?.use { if (it.moveToFirst()) it.getLong(0) else null }
    } catch (e: Exception) {
        null
    }

    fun newestThreadId(): Long? = try {
        resolver.query(Telephony.Sms.CONTENT_URI, arrayOf(Telephony.Sms.THREAD_ID), null, null, "${Telephony.Sms.DATE} DESC LIMIT 1")
            ?.use { if (it.moveToFirst()) it.getLong(0) else null }
    } catch (e: Exception) {
        null
    }

    private fun unreadCounts(): Map<Long, Int> {
        val counts = HashMap<Long, Int>()
        try {
            resolver.query(Telephony.Sms.Inbox.CONTENT_URI, arrayOf(Telephony.Sms.THREAD_ID), "${Telephony.Sms.READ} = 0", null, null)?.use { c ->
                while (c.moveToNext()) counts.merge(c.getLong(0), 1, Int::plus)
            }
        } catch (e: Exception) {
            log.warn("Unread count query failed", e)
        }
        return counts
    }

    private fun latestSmsTypes(): Map<Long, Boolean> {
        val types = HashMap<Long, Boolean>()
        try {
            resolver.query(Telephony.Sms.CONTENT_URI, arrayOf(Telephony.Sms.THREAD_ID, Telephony.Sms.TYPE), null, null, "${Telephony.Sms.DATE} DESC LIMIT 2000")?.use { c ->
                while (c.moveToNext()) types.putIfAbsent(c.getLong(0), c.getInt(1) != Telephony.Sms.MESSAGE_TYPE_INBOX)
            }
        } catch (e: Exception) {
            log.warn("Latest message query failed", e)
        }
        return types
    }

    private fun canonicalAddresses(recipientIds: String?): List<String> {
        val ids = recipientIds?.split(' ')?.filter { it.isNotBlank() } ?: return emptyList()
        return ids.mapNotNull { id ->
            resolver.query(Uri.parse("content://mms-sms/canonical-address/$id"), arrayOf("address"), null, null, null)
                ?.use { if (it.moveToFirst()) it.getString(0) else null }
        }
    }

    private fun mmsParts(id: Long): Pair<String?, Boolean> {
        val text = StringBuilder()
        var attachment = false
        resolver.query(Uri.parse("content://mms/part"), arrayOf("_id", "ct", "text"), "mid = ?", arrayOf(id.toString()), null)?.use { c ->
            while (c.moveToNext()) {
                when (val type = c.getString(1)) {
                    "text/plain" -> c.getString(2)?.let { if (text.isNotEmpty()) text.append('\n'); text.append(it) }
                    "application/smil" -> Unit
                    else -> if (type != null) attachment = true
                }
            }
        }
        return (text.toString().ifEmpty { null }) to attachment
    }

    private fun mmsAddress(id: Long, incoming: Boolean): String? {
        // 137 = PduHeaders.FROM, 151 = PduHeaders.TO
        val type = if (incoming) "137" else "151"
        return resolver.query(Uri.parse("content://mms/$id/addr"), arrayOf("address"), "type = ?", arrayOf(type), null)
            ?.use { if (it.moveToFirst()) it.getString(0)?.takeIf { a -> a != "insert-address-token" } else null }
    }

    private fun smsBox(type: Int) = when (type) {
        Telephony.Sms.MESSAGE_TYPE_INBOX -> "inbox"
        Telephony.Sms.MESSAGE_TYPE_SENT -> "sent"
        Telephony.Sms.MESSAGE_TYPE_DRAFT -> "draft"
        Telephony.Sms.MESSAGE_TYPE_OUTBOX -> "outbox"
        Telephony.Sms.MESSAGE_TYPE_FAILED -> "failed"
        Telephony.Sms.MESSAGE_TYPE_QUEUED -> "queued"
        else -> "inbox"
    }

    private fun mmsBox(box: Int) = when (box) {
        Telephony.Mms.MESSAGE_BOX_INBOX -> "inbox"
        Telephony.Mms.MESSAGE_BOX_SENT -> "sent"
        Telephony.Mms.MESSAGE_BOX_DRAFTS -> "draft"
        Telephony.Mms.MESSAGE_BOX_OUTBOX -> "outbox"
        Telephony.Mms.MESSAGE_BOX_FAILED -> "failed"
        else -> "inbox"
    }

    private fun requireRead() {
        if (!Permissions.has(context, Manifest.permission.READ_SMS)) throw SecurityException("READ_SMS not granted")
    }

    private companion object {
        const val ACTION_SENT = "dev.phonebridge.android.SMS_SENT"
        const val EXTRA_PART = "part"
        const val SEND_TIMEOUT_MS = 60_000L
    }
}
