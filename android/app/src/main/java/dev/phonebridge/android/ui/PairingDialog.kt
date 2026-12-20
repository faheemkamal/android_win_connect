package dev.phonebridge.android.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.link.PairingState

@Composable
fun PairingDialog(state: PairingState) {
    val controller = AppGraph.pairing
    when (state) {
        PairingState.Idle -> Unit

        is PairingState.Searching -> {
            var manual by remember { mutableStateOf("") }
            AlertDialog(
                onDismissRequest = controller::cancel,
                title = { Text("Pair with your PC") },
                text = {
                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        Text("On the PC, open PhoneBridge and click \"Add phone\". Your PC appears here; tap it.")
                        if (state.found.isEmpty()) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                CircularProgressIndicator(modifier = Modifier.size(20.dp), strokeWidth = 2.dp)
                                Spacer(Modifier.width(12.dp))
                                Text("Looking for PCs on this Wi-Fi…")
                            }
                        } else {
                            state.found.forEach { pc ->
                                Column(
                                    Modifier
                                        .fillMaxWidth()
                                        .clickable { controller.pair(pc) }
                                        .padding(vertical = 8.dp),
                                ) {
                                    Text(pc.name, fontWeight = FontWeight.Medium)
                                    Text(pc.address, style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                        HorizontalDivider()
                        Text("Not showing up? Enter the address shown in PhoneBridge on the PC:", style = MaterialTheme.typography.bodySmall)
                        OutlinedTextField(
                            value = manual,
                            onValueChange = { manual = it },
                            label = { Text("PC address, e.g. 192.168.1.20") },
                            singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                            modifier = Modifier.fillMaxWidth(),
                        )
                    }
                },
                confirmButton = {
                    TextButton(enabled = manual.isNotBlank(), onClick = { controller.pairManual(manual) }) { Text("Connect") }
                },
                dismissButton = { TextButton(onClick = controller::cancel) { Text("Cancel") } },
            )
        }

        is PairingState.Connecting -> AlertDialog(
            onDismissRequest = controller::cancel,
            title = { Text("Connecting") },
            text = {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    CircularProgressIndicator(modifier = Modifier.size(20.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(12.dp))
                    Text("Connecting to ${state.name}…")
                }
            },
            confirmButton = {},
            dismissButton = { TextButton(onClick = controller::cancel) { Text("Cancel") } },
        )

        is PairingState.Confirm -> AlertDialog(
            onDismissRequest = {},
            title = { Text("Check the code") },
            text = {
                Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    Text("Make sure ${state.pcName} shows the same code, then tap Pair on both devices.")
                    Text(
                        state.code,
                        fontSize = 40.sp,
                        fontFamily = FontFamily.Monospace,
                        fontWeight = FontWeight.Bold,
                        textAlign = TextAlign.Center,
                        modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp),
                    )
                }
            },
            confirmButton = { TextButton(onClick = { controller.confirm(true) }) { Text("Pair") } },
            dismissButton = { TextButton(onClick = { controller.confirm(false) }) { Text("Codes differ") } },
        )

        is PairingState.Done -> AlertDialog(
            onDismissRequest = controller::cancel,
            title = { Text("Paired") },
            text = { Text("This phone is now paired with ${state.pcName}. Finish the setup steps on the main screen so calls, messages and notifications work.") },
            confirmButton = { TextButton(onClick = controller::cancel) { Text("OK") } },
        )

        is PairingState.Failed -> AlertDialog(
            onDismissRequest = controller::cancel,
            title = { Text("Could not pair") },
            text = { Text(state.message) },
            confirmButton = { TextButton(onClick = controller::startSearch) { Text("Try again") } },
            dismissButton = { TextButton(onClick = controller::cancel) { Text("Close") } },
        )
    }
}
