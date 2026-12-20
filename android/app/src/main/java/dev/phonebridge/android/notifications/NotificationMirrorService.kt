package dev.phonebridge.android.notifications

import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import dev.phonebridge.android.AppGraph

/** System entry point for notification access; all logic lives in [NotificationBridge]. */
class NotificationMirrorService : NotificationListenerService() {
    override fun onListenerConnected() {
        AppGraph.notifications.attach(this)
    }

    override fun onListenerDisconnected() {
        AppGraph.notifications.detach(this)
    }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        AppGraph.notifications.onPosted(sbn)
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        AppGraph.notifications.onRemoved(sbn)
    }
}
