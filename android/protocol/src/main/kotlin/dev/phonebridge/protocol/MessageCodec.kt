package dev.phonebridge.protocol

import kotlinx.serialization.KSerializer
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.put
import kotlin.reflect.KClass

/** A decoded message plus its envelope fields. [body] is null for message types this build does not know. */
data class Envelope(
    val type: String,
    val body: Message?,
    val id: Int? = null,
    val replyTo: Int? = null,
    val raw: JsonObject? = null,
)

/** Maps message types to serializers and handles the flat JSON envelope. */
object MessageCodec {
    val json = Json {
        ignoreUnknownKeys = true
        explicitNulls = false
        encodeDefaults = true
        coerceInputValues = true
    }

    private class Entry(val type: String, val kclass: KClass<out Message>, val serializer: KSerializer<out Message>)

    private val entries = listOf(
        Entry("hello", Hello::class, Hello.serializer()),
        Entry("pair.commit", PairCommit::class, PairCommit.serializer()),
        Entry("pair.nonce", PairNonce::class, PairNonce.serializer()),
        Entry("pair.reveal", PairReveal::class, PairReveal.serializer()),
        Entry("pair.confirm", PairConfirm::class, PairConfirm.serializer()),
        Entry("ping", Ping::class, Ping.serializer()),
        Entry("pong", Pong::class, Pong.serializer()),
        Entry("ack", Ack::class, Ack.serializer()),
        Entry("error", ErrorMessage::class, ErrorMessage.serializer()),
        Entry("unpair", Unpair::class, Unpair.serializer()),

        Entry("call.state", CallStateMessage::class, CallStateMessage.serializer()),
        Entry("call.ended", CallEnded::class, CallEnded.serializer()),
        Entry("call.answer", CallAnswer::class, CallAnswer.serializer()),
        Entry("call.reject", CallReject::class, CallReject.serializer()),
        Entry("call.hangup", CallHangup::class, CallHangup.serializer()),
        Entry("call.dial", CallDial::class, CallDial.serializer()),
        Entry("call.mute", CallMute::class, CallMute.serializer()),

        Entry("contacts.get", ContactsGet::class, ContactsGet.serializer()),
        Entry("contacts.list", ContactsList::class, ContactsList.serializer()),
        Entry("contact.photo.get", ContactPhotoGet::class, ContactPhotoGet.serializer()),
        Entry("contact.photo", ContactPhoto::class, ContactPhoto.serializer()),
        Entry("calllog.get", CallLogGet::class, CallLogGet.serializer()),
        Entry("calllog.list", CallLogList::class, CallLogList.serializer()),
        Entry("calllog.changed", CallLogChanged::class, CallLogChanged.serializer()),

        Entry("sms.threads.get", SmsThreadsGet::class, SmsThreadsGet.serializer()),
        Entry("sms.threads", SmsThreads::class, SmsThreads.serializer()),
        Entry("sms.messages.get", SmsMessagesGet::class, SmsMessagesGet.serializer()),
        Entry("sms.messages", SmsMessages::class, SmsMessages.serializer()),
        Entry("sms.send", SmsSend::class, SmsSend.serializer()),
        Entry("sms.sendResult", SmsSendResult::class, SmsSendResult.serializer()),
        Entry("sms.received", SmsReceived::class, SmsReceived.serializer()),
        Entry("sms.changed", SmsChanged::class, SmsChanged.serializer()),

        Entry("notif.posted", NotifPosted::class, NotifPosted.serializer()),
        Entry("notif.removed", NotifRemoved::class, NotifRemoved.serializer()),
        Entry("notif.list.get", NotifListGet::class, NotifListGet.serializer()),
        Entry("notif.list", NotifList::class, NotifList.serializer()),
        Entry("notif.dismiss", NotifDismiss::class, NotifDismiss.serializer()),
        Entry("notif.action", NotifAction::class, NotifAction.serializer()),
        Entry("notif.reply", NotifReply::class, NotifReply.serializer()),

        Entry("status", DeviceStatus::class, DeviceStatus.serializer()),
    )

    private val byType = entries.associateBy { it.type }
    private val byClass = entries.associateBy { it.kclass }

    fun typeOf(message: Message): String =
        byClass[message::class]?.type ?: throw IllegalArgumentException("${message::class.simpleName} is not a registered message type")

    fun isKnownType(type: String) = type in byType

    @Suppress("UNCHECKED_CAST")
    fun encode(message: Message, id: Int? = null, replyTo: Int? = null): ByteArray {
        val entry = byClass[message::class] ?: throw IllegalArgumentException("${message::class.simpleName} is not a registered message type")
        val fields = json.encodeToJsonElement(entry.serializer as KSerializer<Message>, message).jsonObject
        val obj = buildJsonObject {
            put("type", entry.type)
            if (id != null) put("id", id)
            if (replyTo != null) put("replyTo", replyTo)
            for ((key, value) in fields) {
                if (key != "type" && key != "id" && key != "replyTo") put(key, value)
            }
        }
        return json.encodeToString(JsonObject.serializer(), obj).toByteArray(Charsets.UTF_8)
    }

    fun decode(bytes: ByteArray): Envelope {
        val obj = try {
            json.parseToJsonElement(bytes.toString(Charsets.UTF_8)) as? JsonObject
        } catch (e: SerializationException) {
            throw ProtocolException("Malformed JSON message: ${e.message}")
        } ?: throw ProtocolException("A message must be a JSON object")

        val typePrimitive = obj["type"] as? JsonPrimitive
        if (typePrimitive == null || !typePrimitive.isString || typePrimitive.content.isEmpty()) {
            throw ProtocolException("A message must have a string 'type'")
        }
        val type = typePrimitive.content
        val id = (obj["id"] as? JsonPrimitive)?.intOrNull
        val replyTo = (obj["replyTo"] as? JsonPrimitive)?.intOrNull

        val entry = byType[type] ?: return Envelope(type, null, id, replyTo, obj)
        val body = try {
            json.decodeFromJsonElement(entry.serializer, obj)
        } catch (e: SerializationException) {
            throw ProtocolException("Invalid '$type' message: ${e.message}")
        } catch (e: IllegalArgumentException) {
            throw ProtocolException("Invalid '$type' message: ${e.message}")
        }
        return Envelope(type, body, id, replyTo, obj)
    }

    fun encodeProbe(probe: DiscoverProbe): ByteArray = json.encodeToString(DiscoverProbe.serializer(), probe).toByteArray(Charsets.UTF_8)

    fun decodeAnnounce(bytes: ByteArray): DiscoverAnnounce? = try {
        json.decodeFromString(DiscoverAnnounce.serializer(), bytes.toString(Charsets.UTF_8)).takeIf { it.type == "announce" }
    } catch (e: Exception) {
        null
    }
}
