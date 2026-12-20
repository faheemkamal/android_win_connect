package dev.phonebridge.protocol

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import java.util.Base64

/** Checks protocol/test-vectors.json, which the C# tests check too. */
class SharedVectorsTest {
    private val vectors: JsonObject by lazy {
        val file = generateSequence(File("").absoluteFile) { it.parentFile }
            .map { File(it, "protocol/test-vectors.json") }
            .first { it.exists() }
        Json.parseToJsonElement(file.readText()).jsonObject
    }

    private fun JsonObject.bytes(name: String) = Base64.getDecoder().decode(this[name]!!.jsonPrimitive.content)

    @Test
    fun pairingCommitmentAndCodeMatchVectors() {
        for (element in vectors["pairing"]!!.jsonArray) {
            val v = element.jsonObject
            val commitment = PairingMath.commitment(v.bytes("fpPhone"), v.bytes("fpPc"), v.bytes("nonceA"))
            assertEquals(v["commitment"]!!.jsonPrimitive.content, Base64.getEncoder().encodeToString(commitment))
            assertEquals(v["code"]!!.jsonPrimitive.content, PairingMath.code(v.bytes("fpPhone"), v.bytes("fpPc"), v.bytes("nonceA"), v.bytes("nonceB")))
        }
    }

    @Test
    fun frameEncodingMatchesVector() {
        for (element in vectors["frames"]!!.jsonArray) {
            val v = element.jsonObject
            val encoded = FrameCodec.encode(Protocol.FRAME_KIND_JSON, v["json"]!!.jsonPrimitive.content.toByteArray())
            assertEquals(v["hex"]!!.jsonPrimitive.content, encoded.joinToString("") { "%02x".format(it) })
        }
    }

    @Test
    fun everySampleMessageDecodesAndRoundTrips() {
        for (element in vectors["messages"]!!.jsonArray) {
            val envelope = MessageCodec.decode(element.jsonPrimitive.content.toByteArray())
            if (!MessageCodec.isKnownType(envelope.type)) {
                assertNull(envelope.body)
                continue
            }
            val body = assertNotNull(envelope.body).let { envelope.body!! }
            val again = MessageCodec.decode(MessageCodec.encode(body, envelope.id, envelope.replyTo))
            assertEquals(envelope.type, again.type)
            assertEquals(envelope.id, again.id)
            assertEquals(envelope.replyTo, again.replyTo)
            assertEquals(body, again.body)
        }
    }

    @Test
    fun sampleFieldsDecodeCorrectly() {
        val samples = vectors["messages"]!!.jsonArray.map { MessageCodec.decode(it.jsonPrimitive.content.toByteArray()) }

        val phoneHello = samples[0].body as Hello
        assertEquals("phone-1", phoneHello.deviceId)
        assertEquals(Intents.CONNECT, phoneHello.intent)
        assertEquals(listOf("calls", "sms"), phoneHello.features)

        val pcHello = samples[1].body as Hello
        assertEquals(true, pcHello.paired)
        assertEquals("A4:C3:F0:11:22:33", pcHello.bluetoothAddress)

        val call = (samples[2].body as CallStateMessage).calls.single()
        assertEquals(CallStates.RINGING, call.state)
        assertEquals("Alice Smith", call.name)
        assertNull(call.connectedAt)

        assertEquals(5, samples[3].id)
        assertEquals("+15551234567", (samples[3].body as CallDial).number)
        assertEquals(5, samples[4].replyTo)
        assertEquals(Ack, samples[4].body)

        assertEquals(ErrorCodes.PERMISSION_DENIED, (samples[5].body as ErrorMessage).code)

        val thread = (samples[6].body as SmsThreads).threads.single()
        assertEquals(42L, thread.threadId)
        assertEquals(2, thread.unread)

        assertEquals("See you \uD83D\uDE00", (samples[7].body as SmsReceived).message.body)
        assertTrue((samples[8].body as NotifPosted).notification.actions.single().isReply)

        val status = samples[9].body as DeviceStatus
        assertEquals(82, status.battery)
        assertEquals(false, status.bluetooth!!.hfpConnected)

        assertEquals("some.future.message", samples[10].type)
        assertNull(samples[10].body)
    }
}
