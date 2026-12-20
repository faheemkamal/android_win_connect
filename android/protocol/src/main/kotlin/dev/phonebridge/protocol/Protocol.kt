package dev.phonebridge.protocol

/** Fixed values from docs/PROTOCOL.md. */
object Protocol {
    const val VERSION = 1
    const val TCP_PORT = 48170
    const val UDP_PORT = 48171

    const val FRAME_HEADER_SIZE = 5
    const val MAX_FRAME_PAYLOAD = 16 * 1024 * 1024
    const val FRAME_KIND_JSON: Byte = 1

    const val PING_INTERVAL_MS = 20_000L
    const val DEAD_TIMEOUT_MS = 60_000L
    const val PAIRING_TIMEOUT_MS = 120_000L
    const val HANDSHAKE_TIMEOUT_MS = 15_000
    const val CONNECT_TIMEOUT_MS = 5_000
    const val DEFAULT_REQUEST_TIMEOUT_MS = 30_000L
}

object Intents {
    const val CONNECT = "connect"
    const val PAIR = "pair"
}

object Platforms {
    const val ANDROID = "android"
    const val WINDOWS = "windows"
}

object ErrorCodes {
    const val NOT_PAIRED = "not_paired"
    const val NOT_IN_PAIRING_MODE = "not_in_pairing_mode"
    const val PAIRING_FAILED = "pairing_failed"
    const val PERMISSION_DENIED = "permission_denied"
    const val UNSUPPORTED = "unsupported"
    const val BAD_REQUEST = "bad_request"
    const val FAILED = "failed"
    const val NO_CALL = "no_call"
}

object CallStates {
    const val RINGING = "ringing"
    const val DIALING = "dialing"
    const val ACTIVE = "active"
    const val HOLDING = "holding"
    const val DISCONNECTED = "disconnected"
}

object CallDirections {
    const val INCOMING = "incoming"
    const val OUTGOING = "outgoing"
    const val UNKNOWN = "unknown"
}

/** Minimal logging hook so the protocol module stays free of Android dependencies. */
fun interface ProtocolLogger {
    fun log(level: Level, message: String, error: Throwable?)

    enum class Level { DEBUG, INFO, WARN, ERROR }

    fun debug(message: String) = log(Level.DEBUG, message, null)
    fun info(message: String) = log(Level.INFO, message, null)
    fun warn(message: String, error: Throwable? = null) = log(Level.WARN, message, error)
    fun error(message: String, error: Throwable? = null) = log(Level.ERROR, message, error)

    companion object {
        val NONE = ProtocolLogger { _, _, _ -> }
        val STDOUT = ProtocolLogger { level, message, error ->
            println("${level.name.padEnd(5)} $message${error?.let { " :: $it" } ?: ""}")
        }
    }
}
