package dev.phonebridge.android.core

import android.content.Context
import android.util.Base64
import dev.phonebridge.protocol.Protocol
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.serialization.Serializable
import kotlinx.serialization.builtins.ListSerializer
import kotlinx.serialization.json.Json

/** A PC whose certificate fingerprint this phone pinned at pairing. */
@Serializable
data class PairedPc(
    val deviceId: String,
    val name: String,
    /** Base64 SHA-256 of the PC's certificate. */
    val fingerprint: String,
    val lastAddress: String? = null,
    val lastPort: Int = Protocol.TCP_PORT,
    val bluetoothAddress: String? = null,
    val pairedAt: Long = System.currentTimeMillis(),
) {
    val fingerprintBytes: ByteArray get() = Base64.decode(fingerprint, Base64.NO_WRAP)
}

class PcStore(context: Context) {
    private val prefs = context.getSharedPreferences("pcs", Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true }
    private val serializer = ListSerializer(PairedPc.serializer())
    private val _pcs = MutableStateFlow(load())
    val pcs: StateFlow<List<PairedPc>> = _pcs

    fun find(deviceId: String): PairedPc? = _pcs.value.firstOrNull { it.deviceId == deviceId }

    @Synchronized
    fun addOrUpdate(pc: PairedPc) = save(_pcs.value.filterNot { it.deviceId == pc.deviceId } + pc)

    @Synchronized
    fun update(deviceId: String, change: (PairedPc) -> PairedPc) {
        val current = find(deviceId) ?: return
        val changed = change(current)
        if (changed != current) addOrUpdate(changed)
    }

    @Synchronized
    fun remove(deviceId: String) = save(_pcs.value.filterNot { it.deviceId == deviceId })

    private fun load(): List<PairedPc> = try {
        prefs.getString(KEY, null)?.let { json.decodeFromString(serializer, it) } ?: emptyList()
    } catch (e: Exception) {
        emptyList()
    }

    private fun save(list: List<PairedPc>) {
        prefs.edit().putString(KEY, json.encodeToString(serializer, list)).apply()
        _pcs.value = list
    }

    private companion object {
        const val KEY = "paired"
    }
}
