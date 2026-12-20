package dev.phonebridge.protocol

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.nio.ByteBuffer

class CodecTest {
    @Test
    fun framesRoundTrip() {
        val out = ByteArrayOutputStream()
        FrameCodec.write(out, 1, "{\"type\":\"ping\"}".toByteArray())
        FrameCodec.write(out, 7, byteArrayOf(1, 2, 3))
        FrameCodec.write(out, 1, ByteArray(0))
        val input = ByteArrayInputStream(out.toByteArray())

        assertEquals("{\"type\":\"ping\"}", String(FrameCodec.read(input)!!.payload))
        val second = FrameCodec.read(input)!!
        assertEquals(7.toByte(), second.kind)
        assertArrayEquals(byteArrayOf(1, 2, 3), second.payload)
        assertEquals(0, FrameCodec.read(input)!!.payload.size)
        assertNull(FrameCodec.read(input))
    }

    @Test
    fun oversizedFrameIsRejected() {
        val header = ByteBuffer.allocate(5).putInt(Protocol.MAX_FRAME_PAYLOAD + 1).put(1).array()
        assertThrows(ProtocolException::class.java) { FrameCodec.read(ByteArrayInputStream(header)) }
    }

    @Test
    fun truncatedFrameThrows() {
        val frame = FrameCodec.encode(1, "{\"type\":\"ping\"}".toByteArray())
        assertThrows(EOFException::class.java) { FrameCodec.read(ByteArrayInputStream(frame.copyOf(10))) }
    }

    @Test
    fun envelopeIsFlatAndMatchesTheCSharpEncoding() {
        assertEquals("{\"type\":\"call.dial\",\"id\":3,\"number\":\"+1555\"}", String(MessageCodec.encode(CallDial("+1555"), id = 3)))
        assertEquals("{\"type\":\"ack\",\"replyTo\":3}", String(MessageCodec.encode(Ack, replyTo = 3)))
        assertEquals("{\"type\":\"call.answer\"}", String(MessageCodec.encode(CallAnswer())))
    }

    @Test
    fun unknownFieldsAreIgnored() {
        val envelope = MessageCodec.decode("{\"type\":\"call.dial\",\"number\":\"1\",\"extra\":true}".toByteArray())
        assertEquals(CallDial("1"), envelope.body)
        assertEquals(Ping, MessageCodec.decode("{\"type\":\"ping\",\"id\":4}".toByteArray()).body)
    }

    @Test
    fun malformedMessagesThrowProtocolException() {
        for (json in listOf("[]", "{\"notype\":1}", "{\"type\":5}", "not json", "{\"type\":\"call.state\",\"calls\":\"wrong\"}")) {
            assertThrows(json, ProtocolException::class.java) { MessageCodec.decode(json.toByteArray()) }
        }
    }

    @Test
    fun codesAreSixDigits() {
        val code = PairingMath.code(PairingMath.newNonce(), PairingMath.newNonce(), PairingMath.newNonce(), PairingMath.newNonce())
        assertTrue(code.matches(Regex("[0-9]{6}")))
        assertEquals("137 293", PairingMath.format("137293"))
    }

    @Test
    fun discoveryProbeUsesProtocolFieldNames() {
        val json = String(MessageCodec.encodeProbe(DiscoverProbe(deviceId = "p1", deviceName = "Pixel", pairing = true)))
        assertEquals("{\"type\":\"discover\",\"protocol\":1,\"deviceId\":\"p1\",\"deviceName\":\"Pixel\",\"pairing\":true}", json)
        val announce = MessageCodec.decodeAnnounce(
            "{\"type\":\"announce\",\"protocol\":1,\"deviceId\":\"pc\",\"deviceName\":\"DESKTOP\",\"port\":48170,\"pairing\":false}".toByteArray(),
        )
        assertEquals("pc", announce!!.deviceId)
        assertNull(MessageCodec.decodeAnnounce("{\"type\":\"discover\",\"deviceId\":\"x\",\"deviceName\":\"y\"}".toByteArray()))
    }
}
