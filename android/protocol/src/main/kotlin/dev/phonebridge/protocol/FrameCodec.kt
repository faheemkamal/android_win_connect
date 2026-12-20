package dev.phonebridge.protocol

import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.nio.ByteBuffer

class ProtocolException(message: String) : IOException(message)

class Frame(val kind: Byte, val payload: ByteArray)

/** Frame layout: u32 big-endian payload length, u8 kind, payload. See docs/PROTOCOL.md §3. */
object FrameCodec {
    fun encode(kind: Byte, payload: ByteArray): ByteArray {
        if (payload.size > Protocol.MAX_FRAME_PAYLOAD) throw ProtocolException("Frame payload too large: ${payload.size} bytes")
        return ByteBuffer.allocate(Protocol.FRAME_HEADER_SIZE + payload.size)
            .putInt(payload.size)
            .put(kind)
            .put(payload)
            .array()
    }

    fun write(output: OutputStream, kind: Byte, payload: ByteArray) {
        output.write(encode(kind, payload))
        output.flush()
    }

    /** Reads one frame; returns null on a clean end of stream before a header starts. */
    fun read(input: InputStream): Frame? {
        val header = ByteArray(Protocol.FRAME_HEADER_SIZE)
        if (!readFully(input, header)) return null
        val length = ByteBuffer.wrap(header, 0, 4).int.toLong() and 0xFFFF_FFFFL
        if (length > Protocol.MAX_FRAME_PAYLOAD) {
            throw ProtocolException("Frame length $length exceeds the ${Protocol.MAX_FRAME_PAYLOAD} byte limit")
        }
        val payload = ByteArray(length.toInt())
        if (payload.isNotEmpty() && !readFully(input, payload)) throw EOFException("Connection closed in the middle of a frame")
        return Frame(header[4], payload)
    }

    private fun readFully(input: InputStream, buffer: ByteArray): Boolean {
        var read = 0
        while (read < buffer.size) {
            val n = input.read(buffer, read, buffer.size - read)
            if (n < 0) {
                if (read == 0) return false
                throw EOFException("Connection closed in the middle of a frame")
            }
            read += n
        }
        return true
    }
}
