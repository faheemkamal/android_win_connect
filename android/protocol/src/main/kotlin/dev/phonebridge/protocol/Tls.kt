package dev.phonebridge.protocol

import java.net.InetSocketAddress
import java.net.Socket
import javax.net.SocketFactory
import java.security.Principal
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509ExtendedKeyManager
import javax.net.ssl.X509ExtendedTrustManager

/**
 * TLS for the phone side. Both peers use self-signed certificates, so chains are never validated.
 * Instead the PC's certificate fingerprint must equal the one pinned at pairing time. During
 * pairing nothing is pinned yet, and the 6-digit code comparison authenticates the connection.
 */
object Tls {
    private const val ALIAS = "phonebridge"

    /** @param pinnedPcFingerprint expected SHA-256 of the PC certificate, or null while pairing. */
    fun clientContext(identity: DeviceIdentity, pinnedPcFingerprint: ByteArray?): SSLContext =
        SSLContext.getInstance("TLS").apply {
            init(arrayOf(IdentityKeyManager(identity)), arrayOf(PinningTrustManager(pinnedPcFingerprint)), SecureRandom())
        }

    /** Opens TCP, then TLS. The returned socket has completed its handshake. */
    /** [socketFactory] lets Android bind the socket to the Wi-Fi network. */
    fun connect(
        context: SSLContext,
        host: String,
        port: Int,
        connectTimeoutMs: Int = Protocol.CONNECT_TIMEOUT_MS,
        socketFactory: SocketFactory = SocketFactory.getDefault(),
    ): SSLSocket {
        val raw = socketFactory.createSocket()
        try {
            raw.connect(InetSocketAddress(host, port), connectTimeoutMs)
            raw.tcpNoDelay = true
            raw.keepAlive = true
            raw.soTimeout = Protocol.HANDSHAKE_TIMEOUT_MS
            val ssl = context.socketFactory.createSocket(raw, host, port, true) as SSLSocket
            ssl.useClientMode = true
            ssl.startHandshake()
            return ssl
        } catch (e: Exception) {
            runCatching { raw.close() }
            throw e
        }
    }

    fun peerFingerprint(socket: SSLSocket): ByteArray {
        val certificate = socket.session.peerCertificates.firstOrNull()
            ?: throw CertificateException("The PC sent no certificate")
        return DeviceIdentity.fingerprintOf(certificate)
    }

    private class IdentityKeyManager(private val identity: DeviceIdentity) : X509ExtendedKeyManager() {
        override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, socket: Socket?) = ALIAS
        override fun chooseEngineClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, engine: SSLEngine?) = ALIAS
        override fun chooseServerAlias(keyType: String?, issuers: Array<out Principal>?, socket: Socket?) = ALIAS
        override fun chooseEngineServerAlias(keyType: String?, issuers: Array<out Principal>?, engine: SSLEngine?) = ALIAS
        override fun getClientAliases(keyType: String?, issuers: Array<out Principal>?) = arrayOf(ALIAS)
        override fun getServerAliases(keyType: String?, issuers: Array<out Principal>?) = arrayOf(ALIAS)
        override fun getCertificateChain(alias: String?): Array<X509Certificate> = arrayOf(identity.certificate)
        override fun getPrivateKey(alias: String?): PrivateKey = identity.privateKey
    }

    private class PinningTrustManager(private val pinned: ByteArray?) : X509ExtendedTrustManager() {
        private fun check(chain: Array<out X509Certificate>?) {
            val leaf = chain?.firstOrNull() ?: throw CertificateException("Empty certificate chain")
            if (pinned != null && !java.security.MessageDigest.isEqual(DeviceIdentity.fingerprintOf(leaf), pinned)) {
                throw CertificateException("The PC's certificate does not match the paired PC")
            }
        }

        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = check(chain)
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = check(chain)
        override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = check(chain)

        // The phone never acts as a TLS server.
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw CertificateException("Not a server")
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, socket: Socket?) = throw CertificateException("Not a server")
        override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?, engine: SSLEngine?) = throw CertificateException("Not a server")

        override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
    }
}
