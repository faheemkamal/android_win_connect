package dev.phonebridge.android

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import dev.phonebridge.android.calls.CallController
import dev.phonebridge.android.calls.CallMonitor
import dev.phonebridge.android.contacts.CallLogRepository
import dev.phonebridge.android.contacts.ContactsRepository
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.android.core.IdentityStore
import dev.phonebridge.android.core.PcStore
import dev.phonebridge.android.link.LinkManager
import dev.phonebridge.android.link.PairingController
import dev.phonebridge.android.notifications.NotificationBridge
import dev.phonebridge.android.sms.SmsRepository
import dev.phonebridge.android.status.StatusMonitor

class PhoneBridgeApp : Application() {
    override fun onCreate() {
        super.onCreate()
        AppGraph.init(this)
        val manager = getSystemService(NotificationManager::class.java)
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_CONNECTION, "Connection status", NotificationManager.IMPORTANCE_LOW).apply {
                description = "Shows whether the phone is connected to your PC"
                setShowBadge(false)
            },
        )
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_ALERTS, "Alerts", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Pairing problems and other things that need your attention"
            },
        )
    }

    companion object {
        const val CHANNEL_CONNECTION = "connection"
        const val CHANNEL_ALERTS = "alerts"
    }
}

/** Process-wide singletons. Created once in [PhoneBridgeApp.onCreate]. */
object AppGraph {
    lateinit var app: Application
        private set

    val log by lazy { AppLog() }
    val identityStore by lazy { IdentityStore(app, log) }
    val pcStore by lazy { PcStore(app) }
    val contacts by lazy { ContactsRepository(app) }
    val callLog by lazy { CallLogRepository(app, contacts) }
    val sms by lazy { SmsRepository(app, contacts, log) }
    val callController by lazy { CallController(app, log) }
    val callMonitor by lazy { CallMonitor(app, contacts, callController, log) }
    val notifications by lazy { NotificationBridge(app, log) }
    val status by lazy { StatusMonitor(app, log) }
    val links by lazy { LinkManager(app, log) }
    val pairing by lazy { PairingController(app, log) }

    fun init(application: Application) {
        app = application
    }
}
