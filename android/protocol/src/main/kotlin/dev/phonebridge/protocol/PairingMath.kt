package dev.phonebridge.protocol

import java.nio.ByteBuffer
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64

/** Commitment and 6-digit code from docs/PROTOCOL.md §4 (Pairing). */
object PairingMath {
    const val NONCE_SIZE = 32
    private val COMMIT_LABEL = "PhoneBridge pairing commit v1".toByteArray(Charsets.UTF_8)
    private val CODE_LABEL = "PhoneBridge pairing code v1".toByteArray(Charsets.UTF_8)
    private val random = SecureRandom()

    fun newNonce(): ByteArray = ByteArray(NONCE_SIZE).also { random.nextBytes(it) }

    fun commitment(fpPhone: ByteArray, fpPc: ByteArray, nonceA: ByteArray): ByteArray =
        sha256(COMMIT_LABEL, fpPhone, fpPc, nonceA)

    fun code(fpPhone: ByteArray, fpPc: ByteArray, nonceA: ByteArray, nonceB: ByteArray): String {
        val digest = sha256(CODE_LABEL, fpPhone, fpPc, nonceA, nonceB)
        val value = ByteBuffer.wrap(digest, 0, 4).int.toLong() and 0xFFFF_FFFFL
        return (value % 1_000_000).toString().padStart(6, '0')
    }

    /** "137293" → "137 293". */
    fun format(code: String): String = if (code.length == 6) "${code.substring(0, 3)} ${code.substring(3)}" else code

    fun sha256(vararg parts: ByteArray): ByteArray {
        val digest = MessageDigest.getInstance("SHA-256")
        parts.forEach(digest::update)
        return digest.digest()
    }
}

internal fun ByteArray.toBase64(): String = Base64.getEncoder().encodeToString(this)
internal fun String.fromBase64(): ByteArray = Base64.getDecoder().decode(this)
