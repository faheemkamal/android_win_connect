package dev.phonebridge.protocol

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.selects.select
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.EOFException
import java.io.IOException
import java.net.Socket
import javax.net.SocketFactory
import javax.net.ssl.SSLSocket

/** The PC on the other end of a session, as identified during the handshake. */
class PcInfo(val deviceId: String, val deviceName: String, val fingerprint: ByteArray, val hello: Hello)

/** Shown to the user while pairing; the PC shows the same code. */
class PairingPrompt(val code: String, val pcName: String) {
    val formattedCode: String get() = PairingMath.format(code)
}

/** Reasons a connect or pair attempt fails that the app reacts to differently. */
sealed class BridgeConnectException(message: String, cause: Throwable? = null) : IOException(message, cause) {
    /** The PC does not (or no longer) recognise this phone. Pair again. */
    class NotPaired(message: String) : BridgeConnectException(message)
    /** The user has not clicked "Add phone" on the PC. */
    class NotInPairingMode(message: String) : BridgeConnectException(message)
    class PairingRejected(val byPc: Boolean) : BridgeConnectException(if (byPc) "Pairing was declined on the PC" else "Pairing was declined on the phone")
    class PairingFailed(message: String) : BridgeConnectException(message)
    class Remote(val code: String, message: String?) : BridgeConnectException(message ?: code)
}

/**
 * Opens sessions with PCs: [connect] for a paired PC, [pair] for a new one.
 *
 * The `scope` passed to both is the session's parent: pass a long-lived scope (such as the
 * service's). The session's job is a child of it, so a block that waits for its children
 * (withTimeout, coroutineScope) would not return while the session is open.
 */
class BridgeClient(
    private val identity: DeviceIdentity,
    private val log: ProtocolLogger = ProtocolLogger.NONE,
    /** Supplies the socket factory per attempt (on Android: the Wi-Fi network's factory). */
    private val socketFactory: () -> SocketFactory = { SocketFactory.getDefault() },
) {
    /** Opens an authenticated session with a PC whose fingerprint was pinned at pairing. */
    suspend fun connect(host: String, port: Int, pcFingerprint: ByteArray, hello: Hello, scope: CoroutineScope): PcSession =
        withContext(Dispatchers.IO) {
            val socket = Tls.connect(Tls.clientContext(identity, pcFingerprint), host, port, socketFactory = socketFactory())
            try {
                val io = FramedIo(socket)
                io.write(hello.copy(intent = Intents.CONNECT))
                val pcHello = io.readExpect<Hello>()
                if (pcHello.paired != true) throw BridgeConnectException.NotPaired("${pcHello.deviceName} no longer has this phone paired")
                if (pcHello.protocol > Protocol.VERSION) throw BridgeConnectException.Remote(ErrorCodes.UNSUPPORTED, "The PC app is newer; update the phone app")
                socket.soTimeout = 0
                PcSession(socket, io, PcInfo(pcHello.deviceId, pcHello.deviceName, Tls.peerFingerprint(socket), pcHello), scope, log)
            } catch (e: Throwable) {
                runCatching { socket.close() }
                throw e
            }
        }

    /**
     * Pairs with a PC that is in pairing mode. [confirm] shows the code and suspends until the user
     * accepts (true) or declines (false); it is cancelled if the PC declines first.
     */
    suspend fun pair(
        host: String,
        port: Int,
        hello: Hello,
        scope: CoroutineScope,
        confirm: suspend (PairingPrompt) -> Boolean,
    ): PcSession = withContext(Dispatchers.IO) {
        val socket = Tls.connect(Tls.clientContext(identity, null), host, port, socketFactory = socketFactory())
        try {
            socket.soTimeout = Protocol.PAIRING_TIMEOUT_MS.toInt()
            val io = FramedIo(socket)
            withTimeout(Protocol.PAIRING_TIMEOUT_MS) {
                io.write(hello.copy(intent = Intents.PAIR))
                val pcHello = io.readExpect<Hello>()
                val fpPc = Tls.peerFingerprint(socket)
                val fpPhone = identity.fingerprint

                val nonceA = PairingMath.newNonce()
                io.write(PairCommit(PairingMath.commitment(fpPhone, fpPc, nonceA).toBase64()))
                val nonceB = io.readExpect<PairNonce>().nonce.fromBase64()
                if (nonceB.size != PairingMath.NONCE_SIZE) throw BridgeConnectException.PairingFailed("Invalid nonce from the PC")
                io.write(PairReveal(nonceA.toBase64()))

                val prompt = PairingPrompt(PairingMath.code(fpPhone, fpPc, nonceA, nonceB), pcHello.deviceName)
                log.info("Pairing with ${pcHello.deviceName}: code ${prompt.formattedCode}")
                confirmBothSides(io, prompt, confirm)

                socket.soTimeout = 0
                PcSession(socket, io, PcInfo(pcHello.deviceId, pcHello.deviceName, fpPc, pcHello), scope, log)
            }
        } catch (e: Throwable) {
            runCatching { socket.close() }
            throw e
        }
    }

    private suspend fun confirmBothSides(io: FramedIo, prompt: PairingPrompt, confirm: suspend (PairingPrompt) -> Boolean) = coroutineScope {
        // The PC's answer can arrive before or after the local user decides.
        val pcAnswer = async(Dispatchers.IO) { io.readExpect<PairConfirm>().accepted }
        val localAnswer = async { confirm(prompt) }
        val pcFirst = select {
            pcAnswer.onAwait { true }
            localAnswer.onAwait { false }
        }
        if (pcFirst) {
            if (!pcAnswer.await()) {
                localAnswer.cancel()
                throw BridgeConnectException.PairingRejected(byPc = true)
            }
            val local = localAnswer.await()
            io.write(PairConfirm(local))
            if (!local) throw BridgeConnectException.PairingRejected(byPc = false)
        } else {
            val local = localAnswer.await()
            io.write(PairConfirm(local))
            if (!local) {
                pcAnswer.cancel()
                throw BridgeConnectException.PairingRejected(byPc = false)
            }
            if (!pcAnswer.await()) throw BridgeConnectException.PairingRejected(byPc = true)
        }
    }
}

/** Blocking framed reads and writes on a socket, used during the handshake and then by [PcSession]. */
internal class FramedIo(socket: Socket) {
    val input = BufferedInputStream(socket.getInputStream())
    val output = BufferedOutputStream(socket.getOutputStream())

    fun write(message: Message, id: Int? = null, replyTo: Int? = null) =
        FrameCodec.write(output, Protocol.FRAME_KIND_JSON, MessageCodec.encode(message, id, replyTo))

    fun read(): Envelope {
        while (true) {
            val frame = FrameCodec.read(input) ?: throw EOFException("The PC closed the connection")
            if (frame.kind != Protocol.FRAME_KIND_JSON) continue
            return MessageCodec.decode(frame.payload)
        }
    }

    inline fun <reified T : Message> readExpect(): T {
        val envelope = read()
        (envelope.body as? ErrorMessage)?.let { throw it.toException() }
        return envelope.body as? T ?: throw ProtocolException("Expected ${T::class.simpleName}, got '${envelope.type}'")
    }
}

internal fun ErrorMessage.toException(): BridgeConnectException = when (code) {
    ErrorCodes.NOT_PAIRED -> BridgeConnectException.NotPaired(message ?: "This phone is not paired with the PC")
    ErrorCodes.NOT_IN_PAIRING_MODE -> BridgeConnectException.NotInPairingMode(message ?: "The PC is not in pairing mode")
    ErrorCodes.PAIRING_FAILED -> BridgeConnectException.PairingFailed(message ?: "Pairing failed")
    else -> BridgeConnectException.Remote(code, message)
}

/** Rethrows cancellation, otherwise runs [block] and logs failures. */
internal suspend inline fun ProtocolLogger.guard(what: String, block: () -> Unit) {
    try {
        block()
    } catch (e: CancellationException) {
        throw e
    } catch (e: Throwable) {
        error("$what failed", e)
    }
}

internal fun SSLSocket.closeQuietly() = runCatching { close() }
