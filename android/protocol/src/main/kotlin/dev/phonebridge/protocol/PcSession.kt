package dev.phonebridge.protocol

import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import java.io.IOException
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import javax.net.ssl.SSLSocket

class SessionClosedException(cause: Throwable? = null) : IOException("The PC connection is closed", cause)

class RemoteErrorException(val code: String, message: String?) : IOException(message ?: code)

/**
 * An established, authenticated session with a PC. Safe to use from any coroutine. Incoming
 * messages are handed to the handler given to [start], one at a time, in arrival order; the
 * handler should launch long work instead of blocking the read loop.
 */
class PcSession internal constructor(
    private val socket: SSLSocket,
    private val io: FramedIo,
    val pc: PcInfo,
    parentScope: CoroutineScope,
    private val log: ProtocolLogger,
) {
    private val job = SupervisorJob(parentScope.coroutineContext[Job])
    private val scope = CoroutineScope(parentScope.coroutineContext + job + Dispatchers.IO)
    private val writeMutex = Mutex()
    private val nextId = AtomicInteger()
    private val pending = ConcurrentHashMap<Int, CompletableDeferred<Envelope>>()
    private val closedFlag = AtomicBoolean(false)
    private val closedDeferred = CompletableDeferred<Throwable?>()

    @Volatile private var lastReceive = now()
    @Volatile private var lastSend = now()

    val isClosed: Boolean get() = closedFlag.get()

    /** Completes with the close reason (null for a clean close). */
    val closed: Deferred<Throwable?> get() = closedDeferred

    val remoteAddress: String? get() = socket.inetAddress?.hostAddress

    fun start(handler: suspend (PcSession, Envelope) -> Unit) {
        scope.launch { readLoop(handler) }
        scope.launch { keepAlive() }
    }

    suspend fun send(message: Message) = sendRaw(message, null, null)

    suspend fun reply(replyTo: Int, message: Message) = sendRaw(message, null, replyTo)

    suspend fun replyError(replyTo: Int, code: String, message: String? = null) = reply(replyTo, ErrorMessage(code, message))

    /** Sends a request and waits for its reply; an `error` reply throws [RemoteErrorException]. */
    suspend fun request(message: Message, timeoutMs: Long = Protocol.DEFAULT_REQUEST_TIMEOUT_MS): Envelope {
        val id = nextId.incrementAndGet()
        val deferred = CompletableDeferred<Envelope>()
        pending[id] = deferred
        try {
            sendRaw(message, id, null)
            val reply = withTimeout(timeoutMs) { deferred.await() }
            (reply.body as? ErrorMessage)?.let { throw RemoteErrorException(it.code, it.message) }
            return reply
        } finally {
            pending.remove(id)
        }
    }

    fun close(reason: Throwable? = null) {
        if (!closedFlag.compareAndSet(false, true)) return
        runCatching { socket.close() }
        val closedException = SessionClosedException(reason)
        pending.values.forEach { it.completeExceptionally(closedException) }
        pending.clear()
        if (reason == null) log.info("Session with ${pc.deviceName} closed") else log.info("Session with ${pc.deviceName} closed: ${reason.message}")
        closedDeferred.complete(reason)
        job.cancel()
    }

    private suspend fun sendRaw(message: Message, id: Int?, replyTo: Int?) {
        if (isClosed) throw SessionClosedException()
        val frame = FrameCodec.encode(Protocol.FRAME_KIND_JSON, MessageCodec.encode(message, id, replyTo))
        writeMutex.withLock {
            withContext(Dispatchers.IO) {
                try {
                    io.output.write(frame)
                    io.output.flush()
                    lastSend = now()
                } catch (e: IOException) {
                    close(e)
                    throw SessionClosedException(e)
                }
            }
        }
    }

    private suspend fun readLoop(handler: suspend (PcSession, Envelope) -> Unit) {
        var error: Throwable? = null
        try {
            while (!isClosed) {
                val frame = FrameCodec.read(io.input) ?: break
                lastReceive = now()
                if (frame.kind != Protocol.FRAME_KIND_JSON) continue
                val envelope = try {
                    MessageCodec.decode(frame.payload)
                } catch (e: ProtocolException) {
                    log.warn("Ignoring a malformed message: ${e.message}")
                    continue
                }
                dispatch(envelope, handler)
            }
        } catch (e: Throwable) {
            if (!isClosed) error = e
        }
        close(error)
    }

    private suspend fun dispatch(envelope: Envelope, handler: suspend (PcSession, Envelope) -> Unit) {
        val replyTo = envelope.replyTo
        if (replyTo != null) {
            pending.remove(replyTo)?.let {
                it.complete(envelope)
                return
            }
        }
        when (envelope.body) {
            Ping -> {
                runCatching { send(Pong) }
                return
            }
            Pong -> return
            else -> Unit
        }
        log.guard("Handler for '${envelope.type}'") { handler(this, envelope) }
    }

    private suspend fun keepAlive() {
        while (!isClosed) {
            delay(5_000)
            val now = now()
            if (now - lastReceive > Protocol.DEAD_TIMEOUT_MS) {
                close(IOException("No data from the PC for 60 seconds"))
                return
            }
            if (now - lastSend > Protocol.PING_INTERVAL_MS) runCatching { send(Ping) }
        }
    }

    private fun now(): Long = System.nanoTime() / 1_000_000
}
