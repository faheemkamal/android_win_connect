package dev.phonebridge.android.link

import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.protocol.Ack
import dev.phonebridge.protocol.CallAnswer
import dev.phonebridge.protocol.CallDial
import dev.phonebridge.protocol.CallHangup
import dev.phonebridge.protocol.CallLogGet
import dev.phonebridge.protocol.CallLogList
import dev.phonebridge.protocol.CallMute
import dev.phonebridge.protocol.CallReject
import dev.phonebridge.protocol.ContactPhoto
import dev.phonebridge.protocol.ContactPhotoGet
import dev.phonebridge.protocol.ContactsGet
import dev.phonebridge.protocol.ContactsList
import dev.phonebridge.protocol.Envelope
import dev.phonebridge.protocol.ErrorCodes
import dev.phonebridge.protocol.Message
import dev.phonebridge.protocol.NotifAction
import dev.phonebridge.protocol.NotifDismiss
import dev.phonebridge.protocol.NotifList
import dev.phonebridge.protocol.NotifListGet
import dev.phonebridge.protocol.NotifReply
import dev.phonebridge.protocol.PcSession
import dev.phonebridge.protocol.SmsMessages
import dev.phonebridge.protocol.SmsMessagesGet
import dev.phonebridge.protocol.SmsSend
import dev.phonebridge.protocol.SmsThreads
import dev.phonebridge.protocol.SmsThreadsGet
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch

/** Carries out requests and commands from the PC and sends the reply. Each runs in its own coroutine. */
class RequestRouter(private val log: AppLog) {
    fun handle(scope: CoroutineScope, session: PcSession, envelope: Envelope) {
        scope.launch {
            val id = envelope.id
            try {
                val reply: Message? = when (val body = envelope.body) {
                    is CallAnswer -> AppGraph.callController.answer().let { Ack }
                    is CallReject -> AppGraph.callController.reject().let { Ack }
                    is CallHangup -> AppGraph.callController.hangUp().let { Ack }
                    is CallDial -> AppGraph.callController.dial(body.number).let { Ack }
                    is CallMute -> AppGraph.callController.mute(body.muted).let { Ack }
                    ContactsGet -> ContactsList(AppGraph.contacts.all())
                    is ContactPhotoGet -> ContactPhoto(body.contactId, AppGraph.contacts.photo(body.contactId))
                    is CallLogGet -> CallLogList(AppGraph.callLog.recent(body.limit))
                    is SmsThreadsGet -> SmsThreads(AppGraph.sms.threads(body.limit))
                    is SmsMessagesGet -> SmsMessages(body.threadId, AppGraph.sms.messages(body.threadId, body.limit, body.before))
                    is SmsSend -> AppGraph.sms.send(body.addresses, body.body)
                    NotifListGet -> NotifList(AppGraph.notifications.active())
                    is NotifDismiss -> AppGraph.notifications.dismiss(body.key).let { Ack }
                    is NotifAction -> AppGraph.notifications.invokeAction(body.key, body.index).let { Ack }
                    is NotifReply -> AppGraph.notifications.reply(body.key, body.index, body.text).let { Ack }
                    else -> {
                        if (id != null) session.replyError(id, ErrorCodes.UNSUPPORTED, "Unsupported request '${envelope.type}'")
                        null
                    }
                }
                if (reply != null && id != null) session.reply(id, reply)
            } catch (e: CancellationException) {
                throw e
            } catch (e: SecurityException) {
                log.warn("'${envelope.type}' needs a permission: ${e.message}")
                replyError(session, id, ErrorCodes.PERMISSION_DENIED, e.message ?: "Permission missing on the phone")
            } catch (e: NoSuchElementException) {
                replyError(session, id, ErrorCodes.BAD_REQUEST, e.message ?: "Not found")
            } catch (e: IllegalArgumentException) {
                replyError(session, id, ErrorCodes.BAD_REQUEST, e.message ?: "Bad request")
            } catch (e: Exception) {
                log.warn("'${envelope.type}' failed", e)
                replyError(session, id, ErrorCodes.FAILED, e.message ?: e.javaClass.simpleName)
            }
        }
    }

    private suspend fun replyError(session: PcSession, id: Int?, code: String, message: String) {
        if (id == null) return
        runCatching { session.replyError(id, code, message) }
    }
}
