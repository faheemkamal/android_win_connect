package dev.phonebridge.android.core

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import dev.phonebridge.protocol.DeviceIdentity
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * The phone's TLS identity. The private key is a normal software EC key (so TLS works the same on
 * every device) stored encrypted with an AES key that never leaves the Android Keystore.
 */
class IdentityStore(context: Context, private val log: AppLog) {
    private val prefs = context.getSharedPreferences("identity", Context.MODE_PRIVATE)

    val identity: DeviceIdentity by lazy { loadOrCreate() }

    private fun loadOrCreate(): DeviceIdentity {
        val id = prefs.getString(KEY_ID, null)
        val cert = prefs.getString(KEY_CERT, null)
        val key = prefs.getString(KEY_PRIVATE, null)
        val iv = prefs.getString(KEY_IV, null)
        if (id != null && cert != null && key != null && iv != null) {
            try {
                val pkcs8 = decrypt(Base64.decode(key, Base64.NO_WRAP), Base64.decode(iv, Base64.NO_WRAP))
                return DeviceIdentity.fromEncoded(id, pkcs8, Base64.decode(cert, Base64.NO_WRAP))
            } catch (e: Exception) {
                log.warn("Stored identity could not be read; creating a new one (PCs must be paired again)", e)
            }
        }
        val identity = DeviceIdentity.generate()
        val (encrypted, newIv) = encrypt(identity.privateKeyPkcs8())
        prefs.edit()
            .putString(KEY_ID, identity.deviceId)
            .putString(KEY_CERT, Base64.encodeToString(identity.certificate.encoded, Base64.NO_WRAP))
            .putString(KEY_PRIVATE, Base64.encodeToString(encrypted, Base64.NO_WRAP))
            .putString(KEY_IV, Base64.encodeToString(newIv, Base64.NO_WRAP))
            .apply()
        log.info("Created device identity ${identity.deviceId}")
        return identity
    }

    private fun wrappingKey(): SecretKey {
        val keyStore = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        (keyStore.getKey(WRAP_ALIAS, null) as? SecretKey)?.let { return it }
        val generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        generator.init(
            KeyGenParameterSpec.Builder(WRAP_ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return generator.generateKey()
    }

    private fun encrypt(plain: ByteArray): Pair<ByteArray, ByteArray> {
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, wrappingKey())
        return cipher.doFinal(plain) to cipher.iv
    }

    private fun decrypt(encrypted: ByteArray, iv: ByteArray): ByteArray {
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, wrappingKey(), GCMParameterSpec(128, iv))
        return cipher.doFinal(encrypted)
    }

    private companion object {
        const val ANDROID_KEYSTORE = "AndroidKeyStore"
        const val WRAP_ALIAS = "phonebridge-identity-wrap"
        const val TRANSFORMATION = "AES/GCM/NoPadding"
        const val KEY_ID = "deviceId"
        const val KEY_CERT = "certificate"
        const val KEY_PRIVATE = "privateKey"
        const val KEY_IV = "privateKeyIv"
    }
}
