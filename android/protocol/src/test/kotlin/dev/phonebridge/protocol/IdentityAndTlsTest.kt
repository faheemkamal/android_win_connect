package dev.phonebridge.protocol

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.security.KeyStore
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.security.interfaces.ECPublicKey
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

class IdentityAndTlsTest {
    @Test
    fun generatedCertificateIsValidAndRoundTrips() {
        val identity = DeviceIdentity.generate("phone-x")
        val cert = identity.certificate
        assertEquals("CN=PhoneBridge phone-x", cert.subjectX500Principal.name)
        assertEquals(cert.subjectX500Principal, cert.issuerX500Principal)
        assertEquals(3, cert.version)
        assertEquals("SHA256withECDSA", cert.sigAlgName)
        assertTrue(cert.publicKey is ECPublicKey)
        cert.checkValidity()
        cert.verify(cert.publicKey)
        assertArrayEquals(MessageDigest.getInstance("SHA-256").digest(cert.encoded), identity.fingerprint)

        val restored = DeviceIdentity.fromEncoded("phone-x", identity.privateKeyPkcs8(), cert.encoded)
        assertArrayEquals(identity.fingerprint, restored.fingerprint)
        assertArrayEquals(identity.privateKey.encoded, restored.privateKey.encoded)
    }

    /** A JVM TLS server that requires a client certificate, standing in for the PC. */
    private class TestTlsServer(serverIdentity: DeviceIdentity) : AutoCloseable {
        val clientCertificate = CompletableFuture<X509Certificate>()
        private val server: SSLServerSocket

        init {
            val keyStore = KeyStore.getInstance("PKCS12").apply {
                load(null)
                setKeyEntry("pc", serverIdentity.privateKey, "x".toCharArray(), arrayOf(serverIdentity.certificate))
            }
            val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(keyStore, "x".toCharArray()) }
            val acceptAll = object : X509TrustManager {
                override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {}
                override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {}
                override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
            }
            val context = SSLContext.getInstance("TLS").apply { init(kmf.keyManagers, arrayOf(acceptAll), SecureRandom()) }
            server = (context.serverSocketFactory.createServerSocket(0) as SSLServerSocket).apply { needClientAuth = true }
            Thread {
                runCatching {
                    (server.accept() as SSLSocket).use { socket ->
                        socket.startHandshake()
                        clientCertificate.complete(socket.session.peerCertificates[0] as X509Certificate)
                        socket.inputStream.read()
                    }
                }.onFailure { clientCertificate.completeExceptionally(it) }
            }.apply { isDaemon = true }.start()
        }

        val port: Int get() = server.localPort
        override fun close() = server.close()
    }

    @Test
    fun clientPresentsItsCertificateAndAcceptsThePinnedServer() {
        val pc = DeviceIdentity.generate("pc")
        val phone = DeviceIdentity.generate("phone")
        TestTlsServer(pc).use { server ->
            Tls.connect(Tls.clientContext(phone, pinnedPcFingerprint = pc.fingerprint), "127.0.0.1", server.port).use { socket ->
                assertArrayEquals(pc.fingerprint, Tls.peerFingerprint(socket))
            }
            val seen = server.clientCertificate.get(5, TimeUnit.SECONDS)
            assertArrayEquals(phone.fingerprint, DeviceIdentity.fingerprintOf(seen))
        }
    }

    @Test
    fun clientRejectsAServerWithTheWrongFingerprint() {
        val pc = DeviceIdentity.generate("pc")
        val impostor = DeviceIdentity.generate("impostor")
        val phone = DeviceIdentity.generate("phone")
        TestTlsServer(impostor).use { server ->
            assertThrows(SSLHandshakeException::class.java) {
                Tls.connect(Tls.clientContext(phone, pinnedPcFingerprint = pc.fingerprint), "127.0.0.1", server.port).close()
            }
        }
    }

    @Test
    fun pairingModeAcceptsAnyServerCertificate() {
        val pc = DeviceIdentity.generate("pc")
        val phone = DeviceIdentity.generate("phone")
        TestTlsServer(pc).use { server ->
            Tls.connect(Tls.clientContext(phone, pinnedPcFingerprint = null), "127.0.0.1", server.port).use { socket ->
                assertArrayEquals(pc.fingerprint, Tls.peerFingerprint(socket))
            }
        }
    }
}
