package dev.phonebridge.android.ui

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.mutableIntStateOf
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.AppPrefs
import dev.phonebridge.android.link.BridgeService

class MainActivity : ComponentActivity() {
    /** Bumped on resume so permission rows re-check after the user returns from Settings. */
    private val resumeTick = mutableIntStateOf(0)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            PhoneBridgeTheme {
                MainScreen(resumeTick = resumeTick.intValue)
            }
        }
    }

    override fun onResume() {
        super.onResume()
        resumeTick.intValue++
        AppGraph.status.refresh()
        // Keep the background connection running whenever there is something to connect to.
        if (AppPrefs(this).serviceEnabled && AppGraph.pcStore.pcs.value.isNotEmpty() && !BridgeService.running.value) {
            runCatching { BridgeService.start(this) }
        } else if (BridgeService.running.value) {
            runCatching { BridgeService.start(this) } // re-applies permissions granted meanwhile
        }
    }
}
