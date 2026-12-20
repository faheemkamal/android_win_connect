package dev.phonebridge.android.sms

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.provider.Telephony
import dev.phonebridge.android.AppGraph
import dev.phonebridge.protocol.SmsMessage
import dev.phonebridge.protocol.SmsReceived

/** Forwards incoming SMS to connected PCs right away (the PC refreshes the thread later). */
class SmsReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Telephony.Sms.Intents.SMS_RECEIVED_ACTION) return
        val links = AppGraph.links
        if (!links.hasSessions) return
        val parts = Telephony.Sms.Intents.getMessagesFromIntent(intent) ?: return
        val pending = goAsync()
        // Long messages arrive as several parts; join them per sender.
        val bySender = parts.filterNotNull().groupBy { it.displayOriginatingAddress ?: it.originatingAddress ?: "" }
        links.launch {
            try {
                for ((address, messages) in bySender) {
                    if (address.isEmpty()) continue
                    val body = messages.joinToString("") { it.displayMessageBody ?: it.messageBody ?: "" }
                    val date = messages.first().timestampMillis.takeIf { it > 0 } ?: System.currentTimeMillis()
                    val threadId = AppGraph.sms.threadIdFor(address) ?: 0L
                    val message = SmsMessage(
                        id = "sms:new-$date",
                        threadId = threadId,
                        address = address,
                        body = body,
                        date = date,
                        box = "inbox",
                        read = false,
                        kind = "sms",
                    )
                    links.broadcast(SmsReceived(message, AppGraph.contacts.nameFor(address)))
                }
            } finally {
                pending.finish()
            }
        }
    }
}
