package dev.phonebridge.protocol

import kotlinx.serialization.Serializable

// Message bodies from docs/PROTOCOL.md. The envelope fields (type, id, replyTo) are added by
// MessageCodec, so they do not appear here. Field names are the JSON names.

/** Marker for every message body. */
sealed interface Message

// ---------------------------------------------------------------- session

@Serializable
data class Hello(
    val protocol: Int = Protocol.VERSION,
    val deviceId: String,
    val deviceName: String,
    val platform: String,
    val appVersion: String,
    val model: String? = null,
    val osVersion: String? = null,
    val bluetoothName: String? = null,
    val bluetoothAddress: String? = null,
    val features: List<String>? = null,
    val intent: String? = null,
    val paired: Boolean? = null,
) : Message

@Serializable data class PairCommit(val commitment: String) : Message
@Serializable data class PairNonce(val nonce: String) : Message
@Serializable data class PairReveal(val nonce: String) : Message
@Serializable data class PairConfirm(val accepted: Boolean) : Message

@Serializable data object Ping : Message
@Serializable data object Pong : Message
@Serializable data object Ack : Message
@Serializable data object Unpair : Message

@Serializable data class ErrorMessage(val code: String, val message: String? = null) : Message

// ---------------------------------------------------------------- calls

@Serializable
data class CallInfo(
    val id: String,
    val state: String,
    val direction: String = CallDirections.UNKNOWN,
    val number: String? = null,
    val name: String? = null,
    val photo: String? = null,
    val startedAt: Long = 0,
    val connectedAt: Long? = null,
)

@Serializable data class CallStateMessage(val calls: List<CallInfo>) : Message
@Serializable data class CallEnded(val id: String, val number: String? = null, val name: String? = null, val missed: Boolean, val durationSec: Long = 0) : Message
@Serializable data class CallAnswer(val callId: String? = null) : Message
@Serializable data class CallReject(val callId: String? = null) : Message
@Serializable data class CallHangup(val callId: String? = null) : Message
@Serializable data class CallDial(val number: String) : Message
@Serializable data class CallMute(val muted: Boolean) : Message

// ---------------------------------------------------------------- contacts and call log

@Serializable data object ContactsGet : Message
@Serializable data class ContactPhone(val number: String, val label: String? = null)
@Serializable
data class Contact(
    val id: String,
    val name: String,
    val numbers: List<ContactPhone> = emptyList(),
    val starred: Boolean = false,
    val hasPhoto: Boolean = false,
)
@Serializable data class ContactsList(val contacts: List<Contact>) : Message
@Serializable data class ContactPhotoGet(val contactId: String) : Message
@Serializable data class ContactPhoto(val contactId: String, val photo: String? = null) : Message

@Serializable data class CallLogGet(val limit: Int = 100) : Message
@Serializable
data class CallLogEntry(
    val id: String,
    val number: String? = null,
    val name: String? = null,
    val type: String = "unknown",
    val date: Long = 0,
    val duration: Long = 0,
)
@Serializable data class CallLogList(val entries: List<CallLogEntry>) : Message
@Serializable data object CallLogChanged : Message

// ---------------------------------------------------------------- sms

@Serializable data class SmsThreadsGet(val limit: Int = 50) : Message
@Serializable
data class SmsThread(
    val threadId: Long,
    val addresses: List<String> = emptyList(),
    val names: List<String?> = emptyList(),
    val snippet: String? = null,
    val date: Long = 0,
    val unread: Int = 0,
    val lastFromMe: Boolean = false,
    val messageCount: Int? = null,
)
@Serializable data class SmsThreads(val threads: List<SmsThread>) : Message

@Serializable data class SmsMessagesGet(val threadId: Long, val limit: Int = 50, val before: Long? = null) : Message
@Serializable
data class SmsMessage(
    val id: String,
    val threadId: Long,
    val address: String? = null,
    val body: String? = null,
    val date: Long = 0,
    val box: String = "inbox",
    val read: Boolean = true,
    val kind: String = "sms",
    val hasAttachment: Boolean = false,
)
@Serializable data class SmsMessages(val threadId: Long, val messages: List<SmsMessage>) : Message
@Serializable data class SmsSend(val addresses: List<String>, val body: String) : Message
@Serializable data class SmsSendResult(val ok: Boolean, val error: String? = null) : Message
@Serializable data class SmsReceived(val message: SmsMessage, val name: String? = null) : Message
@Serializable data class SmsChanged(val threadId: Long? = null) : Message

// ---------------------------------------------------------------- notifications

@Serializable data class NotificationAction(val index: Int, val title: String, val isReply: Boolean = false)
@Serializable
data class PhoneNotification(
    val key: String,
    val packageName: String,
    val appName: String,
    val title: String? = null,
    val text: String? = null,
    val subText: String? = null,
    val time: Long = 0,
    val icon: String? = null,
    val largeIcon: String? = null,
    val actions: List<NotificationAction> = emptyList(),
    val clearable: Boolean = true,
    val category: String? = null,
    val fromSmsApp: Boolean = false,
)
@Serializable data class NotifPosted(val notification: PhoneNotification) : Message
@Serializable data class NotifRemoved(val key: String) : Message
@Serializable data object NotifListGet : Message
@Serializable data class NotifList(val notifications: List<PhoneNotification>) : Message
@Serializable data class NotifDismiss(val key: String) : Message
@Serializable data class NotifAction(val key: String, val index: Int) : Message
@Serializable data class NotifReply(val key: String, val index: Int, val text: String) : Message

// ---------------------------------------------------------------- status

@Serializable
data class BluetoothStatus(
    val enabled: Boolean = false,
    val pcBonded: Boolean? = null,
    val hfpConnected: Boolean? = null,
)

@Serializable
data class DeviceStatus(
    val battery: Int? = null,
    val charging: Boolean? = null,
    val permissions: Map<String, Boolean>? = null,
    val bluetooth: BluetoothStatus? = null,
    val defaultSmsPackage: String? = null,
) : Message

// ---------------------------------------------------------------- discovery (UDP, not framed)

@Serializable
data class DiscoverProbe(
    val type: String = "discover",
    val protocol: Int = Protocol.VERSION,
    val deviceId: String,
    val deviceName: String,
    val pairing: Boolean = false,
)

@Serializable
data class DiscoverAnnounce(
    val type: String = "announce",
    val protocol: Int = Protocol.VERSION,
    val deviceId: String,
    val deviceName: String,
    val port: Int = Protocol.TCP_PORT,
    val pairing: Boolean = false,
)
