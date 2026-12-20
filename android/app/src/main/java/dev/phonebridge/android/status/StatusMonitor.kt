package dev.phonebridge.android.status

import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothHeadset
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.provider.Telephony
import androidx.core.content.ContextCompat
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.protocol.BluetoothStatus
import dev.phonebridge.protocol.DeviceStatus
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow

/**
 * Battery, granted permissions and Bluetooth hands-free state, sent to the PC as `status`.
 * Only distinct values are emitted, so PCs get an update exactly when something changes.
 */
class StatusMonitor(private val context: Context, private val log: AppLog) {
    private val _status = MutableStateFlow(DeviceStatus())
    val status: StateFlow<DeviceStatus> = _status

    @Volatile private var battery: Int? = null
    @Volatile private var charging: Boolean? = null
    @Volatile private var headset: BluetoothHeadset? = null
    private var receiver: BroadcastReceiver? = null

    fun start() {
        if (receiver != null) return
        receiver = object : BroadcastReceiver() {
            override fun onReceive(ctx: Context, intent: Intent) {
                if (intent.action == Intent.ACTION_BATTERY_CHANGED) readBattery(intent)
                refresh()
            }
        }
        val filter = IntentFilter().apply {
            addAction(Intent.ACTION_BATTERY_CHANGED)
            addAction(BluetoothAdapter.ACTION_STATE_CHANGED)
            addAction(BluetoothHeadset.ACTION_CONNECTION_STATE_CHANGED)
        }
        ContextCompat.registerReceiver(context, receiver, filter, ContextCompat.RECEIVER_EXPORTED)?.let(::readBattery)
        connectHeadsetProxy()
        refresh()
    }

    fun stop() {
        receiver?.let { runCatching { context.unregisterReceiver(it) } }
        receiver = null
        headset?.let { proxy ->
            runCatching { context.getSystemService(BluetoothManager::class.java)?.adapter?.closeProfileProxy(BluetoothProfile.HEADSET, proxy) }
        }
        headset = null
    }

    fun refresh() {
        _status.value = DeviceStatus(
            battery = battery,
            charging = charging,
            permissions = Permissions.summary(context),
            bluetooth = bluetoothStatus(),
            defaultSmsPackage = runCatching { Telephony.Sms.getDefaultSmsPackage(context) }.getOrNull(),
        )
    }

    private fun readBattery(intent: Intent) {
        val level = intent.getIntExtra(BatteryManager.EXTRA_LEVEL, -1)
        val scale = intent.getIntExtra(BatteryManager.EXTRA_SCALE, -1)
        if (level >= 0 && scale > 0) battery = level * 100 / scale
        charging = intent.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) != 0
    }

    private fun connectHeadsetProxy() {
        if (!Permissions.hasAll(context, Permissions.BLUETOOTH)) return
        try {
            context.getSystemService(BluetoothManager::class.java)?.adapter?.getProfileProxy(context, object : BluetoothProfile.ServiceListener {
                override fun onServiceConnected(profile: Int, proxy: BluetoothProfile) {
                    headset = proxy as? BluetoothHeadset
                    refresh()
                }

                override fun onServiceDisconnected(profile: Int) {
                    headset = null
                }
            }, BluetoothProfile.HEADSET)
        } catch (e: SecurityException) {
            log.warn("Bluetooth permission missing", e)
        }
    }

    /** Whether a paired PC is bonded and connected as this phone's hands-free device. */
    private fun bluetoothStatus(): BluetoothStatus? {
        val adapter = context.getSystemService(BluetoothManager::class.java)?.adapter ?: return null
        if (!Permissions.hasAll(context, Permissions.BLUETOOTH)) return BluetoothStatus(enabled = adapter.isEnabled)
        if (headset == null) connectHeadsetProxy()
        return try {
            val pcs = AppGraph.pcStore.pcs.value
            val addresses = pcs.mapNotNull { it.bluetoothAddress?.uppercase() }.toSet()
            val names = pcs.map { it.name.lowercase() }.toSet()
            fun isPc(address: String?, name: String?) =
                address?.uppercase() in addresses || (addresses.isEmpty() && name?.lowercase() in names)
            val bonded = adapter.bondedDevices.orEmpty().any { isPc(it.address, it.name) }
            val connected = headset?.connectedDevices.orEmpty().any { isPc(it.address, it.name) }
            BluetoothStatus(enabled = adapter.isEnabled, pcBonded = bonded, hfpConnected = connected)
        } catch (e: SecurityException) {
            BluetoothStatus(enabled = adapter.isEnabled)
        }
    }
}
