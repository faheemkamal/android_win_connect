package dev.phonebridge.protocol

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.math.BigInteger
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.Signature
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.security.spec.PKCS8EncodedKeySpec
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.UUID

/**
 * This device's stable id plus its self-signed ECDSA P-256 certificate and private key.
 * Persist it with [privateKeyPkcs8] and [certificate].encoded; restore it with [fromEncoded].
 */
class DeviceIdentity(
    val deviceId: String,
    val privateKey: PrivateKey,
    val certificate: X509Certificate,
) {
    val fingerprint: ByteArray = fingerprintOf(certificate)

    fun privateKeyPkcs8(): ByteArray = privateKey.encoded

    companion object {
        fun generate(deviceId: String = UUID.randomUUID().toString().replace("-", "")): DeviceIdentity {
            val generator = KeyPairGenerator.getInstance("EC")
            generator.initialize(ECGenParameterSpec("secp256r1"))
            val keyPair = generator.generateKeyPair()
            return DeviceIdentity(deviceId, keyPair.private, SelfSignedCertificate.create(keyPair, "PhoneBridge $deviceId"))
        }

        fun fromEncoded(deviceId: String, pkcs8: ByteArray, certificateDer: ByteArray): DeviceIdentity {
            val key = KeyFactory.getInstance("EC").generatePrivate(PKCS8EncodedKeySpec(pkcs8))
            return DeviceIdentity(deviceId, key, parseCertificate(certificateDer))
        }

        fun fingerprintOf(certificate: java.security.cert.Certificate): ByteArray =
            MessageDigest.getInstance("SHA-256").digest(certificate.encoded)

        fun parseCertificate(der: ByteArray): X509Certificate =
            CertificateFactory.getInstance("X.509").generateCertificate(ByteArrayInputStream(der)) as X509Certificate
    }
}

/**
 * Builds a minimal self-signed X.509 v3 certificate (ecdsa-with-SHA256, no extensions) using only
 * the JDK, so it works the same on Android and on a plain JVM without Bouncy Castle.
 */
internal object SelfSignedCertificate {
    private val OID_ECDSA_SHA256 = byteArrayOf(0x2A, 0x86.toByte(), 0x48, 0xCE.toByte(), 0x3D, 0x04, 0x03, 0x02) // 1.2.840.10045.4.3.2
    private val OID_COMMON_NAME = byteArrayOf(0x55, 0x04, 0x03) // 2.5.4.3
    private const val YEARS_VALID = 20

    fun create(keyPair: KeyPair, commonName: String, now: Date = Date()): X509Certificate {
        val serial = ByteArray(16).also { SecureRandom().nextBytes(it) }
        serial[0] = (serial[0].toInt() and 0x7F).toByte() // positive INTEGER
        val notBefore = Date(now.time - 24L * 3600 * 1000)
        val notAfter = Date(now.time + YEARS_VALID * 365L * 24 * 3600 * 1000)
        val algorithm = sequence(tlv(0x06, OID_ECDSA_SHA256))
        val name = sequence(tlv(0x31, sequence(tlv(0x06, OID_COMMON_NAME), tlv(0x0C, commonName.toByteArray(Charsets.UTF_8)))))

        val tbs = sequence(
            tlv(0xA0, tlv(0x02, byteArrayOf(2))), // [0] EXPLICIT version v3
            tlv(0x02, BigInteger(1, serial).toByteArray()),
            algorithm,
            name,
            sequence(time(notBefore), time(notAfter)),
            name,
            keyPair.public.encoded, // SubjectPublicKeyInfo, already DER
        )
        val signature = Signature.getInstance("SHA256withECDSA").run {
            initSign(keyPair.private)
            update(tbs)
            sign()
        }
        val der = sequence(tbs, algorithm, tlv(0x03, byteArrayOf(0) + signature))
        return DeviceIdentity.parseCertificate(der).also { it.verify(keyPair.public) }
    }

    private fun time(date: Date): ByteArray {
        val utc = TimeZone.getTimeZone("UTC")
        val year = java.util.Calendar.getInstance(utc).apply { time = date }.get(java.util.Calendar.YEAR)
        // RFC 5280: UTCTime through 2049, GeneralizedTime from 2050.
        return if (year < 2050) {
            tlv(0x17, SimpleDateFormat("yyMMddHHmmss'Z'", Locale.US).apply { timeZone = utc }.format(date).toByteArray(Charsets.US_ASCII))
        } else {
            tlv(0x18, SimpleDateFormat("yyyyMMddHHmmss'Z'", Locale.US).apply { timeZone = utc }.format(date).toByteArray(Charsets.US_ASCII))
        }
    }

    private fun sequence(vararg parts: ByteArray): ByteArray = tlv(0x30, concat(*parts))

    private fun tlv(tag: Int, value: ByteArray): ByteArray {
        val out = ByteArrayOutputStream()
        out.write(tag)
        val length = value.size
        when {
            length < 0x80 -> out.write(length)
            length < 0x100 -> { out.write(0x81); out.write(length) }
            length < 0x10000 -> { out.write(0x82); out.write(length shr 8); out.write(length and 0xFF) }
            else -> { out.write(0x83); out.write(length shr 16); out.write((length shr 8) and 0xFF); out.write(length and 0xFF) }
        }
        out.write(value)
        return out.toByteArray()
    }

    private fun concat(vararg parts: ByteArray): ByteArray {
        val out = ByteArrayOutputStream()
        parts.forEach(out::write)
        return out.toByteArray()
    }
}
