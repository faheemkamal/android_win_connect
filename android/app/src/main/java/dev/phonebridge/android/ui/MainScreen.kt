package dev.phonebridge.android.ui

import android.annotation.SuppressLint
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Call
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Email
import androidx.compose.material.icons.filled.Info
import androidx.compose.material.icons.filled.Lock
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Phone
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Card
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.AppPrefs
import dev.phonebridge.android.core.PairedPc
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.android.link.BridgeService
import dev.phonebridge.android.link.LinkState
import dev.phonebridge.android.notifications.NotificationMirrorService

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MainScreen(resumeTick: Int) {
    val pcs by AppGraph.pcStore.pcs.collectAsState()
    val states by AppGraph.links.states.collectAsState()
    val running by BridgeService.running.collectAsState()
    val status by AppGraph.status.status.collectAsState()
    val pairing by AppGraph.pairing.state.collectAsState()
    val logLines by AppGraph.log.recent.collectAsState()

    Scaffold(topBar = { TopAppBar(title = { Text("PhoneBridge") }) }) { padding ->
        LazyColumn(
            contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = padding.calculateTopPadding() + 8.dp, bottom = padding.calculateBottomPadding() + 24.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            item { ConnectionCard(pcs, states, running) }
            item { SetupCard(resumeTick) }
            item { BluetoothCard(status.bluetooth?.enabled, status.bluetooth?.pcBonded, status.bluetooth?.hfpConnected, pcs.isNotEmpty()) }
            item { LogCard(logLines) }
        }
    }
    PairingDialog(pairing)
}

@Composable
private fun SectionCard(title: String, content: @Composable () -> Unit) {
    Card(modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text(title, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
            content()
        }
    }
}

@Composable
private fun ConnectionCard(pcs: List<PairedPc>, states: Map<String, LinkState>, running: Boolean) {
    val context = LocalContext.current
    var forget by remember { mutableStateOf<PairedPc?>(null) }
    SectionCard("Your PC") {
        if (pcs.isEmpty()) {
            Text("Not paired yet. On your PC, open PhoneBridge and click \"Add phone\". Then tap the button below. Both devices must be on the same Wi-Fi.")
            Button(onClick = { AppGraph.pairing.startSearch() }) { Text("Pair with PC") }
        } else {
            pcs.forEach { pc ->
                Row(verticalAlignment = Alignment.CenterVertically) {
                    val state = states[pc.deviceId]
                    StatusIcon(ok = state is LinkState.Connected)
                    Spacer(Modifier.width(12.dp))
                    Column(Modifier.weight(1f)) {
                        Text(pc.name, fontWeight = FontWeight.Medium)
                        Text(
                            when {
                                !running -> "Background connection is off"
                                state is LinkState.Connected -> "Connected${state.address?.let { " ($it)" } ?: ""}"
                                state is LinkState.WaitingForNetwork -> "Waiting for Wi-Fi"
                                else -> "Looking for the PC…"
                            },
                            style = MaterialTheme.typography.bodySmall,
                        )
                    }
                    IconButton(onClick = { forget = pc }) { Icon(Icons.Filled.Delete, contentDescription = "Forget ${pc.name}") }
                }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text("Stay connected in the background", Modifier.weight(1f))
                Switch(checked = running, onCheckedChange = { on ->
                    AppPrefs(context).serviceEnabled = on
                    if (on) BridgeService.start(context) else BridgeService.stop(context)
                })
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = { AppGraph.links.retryNow() }) { Text("Reconnect now") }
                OutlinedButton(onClick = { AppGraph.pairing.startSearch() }) { Text("Pair another PC") }
            }
        }
        AppGraph.links.net.localAddress()?.let {
            Text("This phone's address: $it", style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
    forget?.let { pc ->
        AlertDialog(
            onDismissRequest = { forget = null },
            title = { Text("Forget ${pc.name}?") },
            text = { Text("The PC will also forget this phone. You can pair again at any time.") },
            confirmButton = { TextButton(onClick = { AppGraph.links.forget(pc.deviceId); forget = null }) { Text("Forget") } },
            dismissButton = { TextButton(onClick = { forget = null }) { Text("Cancel") } },
        )
    }
}

@Composable
private fun SetupCard(resumeTick: Int) {
    val context = LocalContext.current
    var tick by remember { mutableIntStateOf(0) }
    val refresh = { tick++; AppGraph.status.refresh(); if (BridgeService.running.value) BridgeService.start(context) }
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) { refresh() }
    // Read both ticks so the rows re-evaluate after a permission dialog or a trip to Settings.
    @Suppress("UNUSED_VARIABLE") val recheck = resumeTick + tick

    SectionCard("Setup") {
        PermissionRow(
            icon = Icons.Filled.Call,
            title = "Calls and caller ID",
            detail = "See who is calling, answer, decline and dial from the PC.",
            granted = Permissions.hasAll(context, Permissions.CALLS),
        ) { launcher.launch(Permissions.CALLS.toTypedArray()) }
        PermissionRow(
            icon = Icons.Filled.Email,
            title = "Text messages",
            detail = "Read and send SMS from the PC.",
            granted = Permissions.hasAll(context, Permissions.SMS),
            restrictedHint = true,
        ) { launcher.launch(Permissions.SMS.toTypedArray()) }
        PermissionRow(
            icon = Icons.Filled.Notifications,
            title = "Notifications from your apps",
            detail = "Show phone notifications on the PC and reply to them.",
            granted = Permissions.notificationAccess(context),
            restrictedHint = true,
        ) { openNotificationAccess(context) }
        if (Permissions.POST_NOTIFICATIONS.isNotEmpty()) {
            PermissionRow(
                icon = Icons.Filled.Info,
                title = "Status notification",
                detail = "Lets PhoneBridge show that it is connected.",
                granted = Permissions.hasAll(context, Permissions.POST_NOTIFICATIONS),
            ) { launcher.launch(Permissions.POST_NOTIFICATIONS.toTypedArray()) }
        }
        if (Permissions.BLUETOOTH.isNotEmpty()) {
            PermissionRow(
                icon = Icons.Filled.Phone,
                title = "Nearby devices (Bluetooth)",
                detail = "Checks that your PC is connected for call audio.",
                granted = Permissions.hasAll(context, Permissions.BLUETOOTH),
            ) { launcher.launch(Permissions.BLUETOOTH.toTypedArray()) }
        }
        PermissionRow(
            icon = Icons.Filled.Lock,
            title = "Run in the background",
            detail = "Stops Android from cutting the connection to save battery.",
            granted = Permissions.ignoringBatteryOptimizations(context),
        ) { requestBatteryExemption(context) }
    }
}

@Composable
private fun PermissionRow(
    icon: ImageVector,
    title: String,
    detail: String,
    granted: Boolean,
    restrictedHint: Boolean = false,
    onGrant: () -> Unit,
) {
    val context = LocalContext.current
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.primary)
            Spacer(Modifier.width(12.dp))
            Column(Modifier.weight(1f)) {
                Text(title, fontWeight = FontWeight.Medium)
                Text(detail, style = MaterialTheme.typography.bodySmall)
            }
            Spacer(Modifier.width(8.dp))
            if (granted) StatusIcon(ok = true) else FilledTonalButton(onClick = onGrant) { Text("Allow") }
        }
        if (!granted && restrictedHint) {
            Text(
                "If Android says this is a restricted setting: open App info, tap ⋮ (top right), choose \"Allow restricted settings\", then tap Allow here again. This is not possible during a phone call.",
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.padding(start = 36.dp, top = 4.dp),
            )
            TextButton(onClick = { openAppInfo(context) }, modifier = Modifier.padding(start = 28.dp)) { Text("Open App info") }
        }
    }
}

@Composable
private fun BluetoothCard(enabled: Boolean?, bonded: Boolean?, hfp: Boolean?, hasPc: Boolean) {
    val context = LocalContext.current
    SectionCard("Talk through the PC (Bluetooth)") {
        Text(
            "Android does not let apps carry phone-call audio over Wi-Fi, so the voice goes over Bluetooth, like a car kit. " +
                "Pair this phone with your PC once in Bluetooth settings; PhoneBridge on the PC then connects it as a hands-free device.",
            style = MaterialTheme.typography.bodyMedium,
        )
        CheckLine("Bluetooth is on", enabled)
        if (hasPc) {
            CheckLine("Phone is paired with the PC", bonded)
            CheckLine("PC is connected for calls", hfp)
        }
        OutlinedButton(onClick = { context.startActivity(Intent(Settings.ACTION_BLUETOOTH_SETTINGS)) }) {
            Icon(Icons.Filled.Settings, contentDescription = null, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(8.dp))
            Text("Bluetooth settings")
        }
    }
}

@Composable
private fun CheckLine(label: String, ok: Boolean?) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        when (ok) {
            true -> StatusIcon(ok = true)
            false -> StatusIcon(ok = false)
            null -> Icon(Icons.Filled.Info, contentDescription = "Unknown", tint = MaterialTheme.colorScheme.outline)
        }
        Spacer(Modifier.width(10.dp))
        Text(label)
    }
}

@Composable
private fun StatusIcon(ok: Boolean) {
    if (ok) Icon(Icons.Filled.CheckCircle, contentDescription = "OK", tint = MaterialTheme.colorScheme.primary)
    else Icon(Icons.Filled.Warning, contentDescription = "Not ready", tint = MaterialTheme.colorScheme.error)
}

@Composable
private fun LogCard(lines: List<String>) {
    var expanded by remember { mutableStateOf(false) }
    SectionCard("Activity log") {
        TextButton(onClick = { expanded = !expanded }) { Text(if (expanded) "Hide" else "Show the last ${minOf(lines.size, 60)} lines") }
        if (expanded) {
            HorizontalDivider()
            lines.takeLast(60).reversed().forEach {
                Text(it, fontFamily = FontFamily.Monospace, fontSize = 11.sp, lineHeight = 14.sp)
            }
        }
    }
}

private fun openNotificationAccess(context: Context) {
    val intent = if (Build.VERSION.SDK_INT >= 30) {
        Intent(Settings.ACTION_NOTIFICATION_LISTENER_DETAIL_SETTINGS)
            .putExtra(Settings.EXTRA_NOTIFICATION_LISTENER_COMPONENT_NAME, ComponentName(context, NotificationMirrorService::class.java).flattenToString())
    } else {
        Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)
    }
    runCatching { context.startActivity(intent) }.onFailure { context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) }
}

@SuppressLint("BatteryLife")
private fun requestBatteryExemption(context: Context) {
    val intent = Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:${context.packageName}"))
    runCatching { context.startActivity(intent) }.onFailure { context.startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)) }
}

private fun openAppInfo(context: Context) {
    context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:${context.packageName}")))
}
