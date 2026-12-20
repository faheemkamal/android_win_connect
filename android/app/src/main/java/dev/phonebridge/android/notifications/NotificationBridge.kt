package dev.phonebridge.android.notifications

import android.app.ActivityOptions
import android.app.Notification
import android.app.NotificationManager
import android.app.RemoteInput
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.drawable.Drawable
import android.os.Build
import android.os.Bundle
import android.provider.Telephony
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import android.telecom.TelecomManager
import android.util.Base64
import android.util.LruCache
import androidx.core.app.NotificationCompat
import dev.phonebridge.android.AppGraph
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.protocol.NotifPosted
import dev.phonebridge.protocol.NotifRemoved
import dev.phonebridge.protocol.NotificationAction
import dev.phonebridge.protocol.PhoneNotification
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import java.io.ByteArrayOutputStream

/**
 * Mirrors phone notifications to the PC and carries out dismiss, action and reply requests from
 * the PC. Ongoing notifications (music, navigation, downloads), call notifications and silent
 * ones are not forwarded.
 */
class NotificationBridge(private val context: Context, private val log: AppLog) {
    @Volatile
    private var service: NotificationListenerService? = null
    private val forwardedKeys = java.util.Collections.synchronizedSet(mutableSetOf<String>())
    private val iconCache = LruCache<String, String>(64)

    // Listener callbacks arrive on the main thread; map and send on one background thread so
    // icon decoding stays off the UI thread and posted/removed keep their order.
    private val serial = CoroutineScope(SupervisorJob() + Dispatchers.Default.limitedParallelism(1))

    val isConnected: Boolean get() = service != null

    fun attach(listener: NotificationListenerService) {
        service = listener
        log.info("Notification access connected")
        AppGraph.status.refresh()
    }

    fun detach(listener: NotificationListenerService) {
        if (service === listener) service = null
        log.info("Notification access disconnected")
    }

    fun onPosted(sbn: StatusBarNotification) {
        if (!AppGraph.links.hasSessions) return
        serial.launch {
            val mapped = map(sbn) ?: return@launch
            forwardedKeys += sbn.key
            val icon = appIcon(mapped.packageName)
            AppGraph.links.broadcastWithIcon(mapped.packageName) { includeIcon ->
                NotifPosted(if (includeIcon) mapped.copy(icon = icon) else mapped)
            }
        }
    }

    fun onRemoved(sbn: StatusBarNotification) {
        val key = sbn.key
        serial.launch {
            if (forwardedKeys.remove(key)) AppGraph.links.broadcast(NotifRemoved(key))
        }
    }

    /** Current notifications for `notif.list`, each with its app icon. */
    fun active(): List<PhoneNotification> {
        val listener = service ?: throw SecurityException("Notification access is off")
        return listener.activeNotifications.orEmpty().mapNotNull { sbn ->
            map(sbn)?.also { forwardedKeys += sbn.key }?.copy(icon = appIcon(sbn.packageName))
        }.sortedByDescending { it.time }
    }

    fun dismiss(key: String) {
        val listener = service ?: throw SecurityException("Notification access is off")
        listener.cancelNotification(key)
    }

    fun invokeAction(key: String, index: Int) {
        val action = findAction(key, index)
        sendAction(action, null)
        log.info("Ran notification action '${action.title}'")
    }

    fun reply(key: String, index: Int, text: String) {
        val action = findAction(key, index)
        val inputs = action.remoteInputs?.takeIf { it.isNotEmpty() } ?: throw IllegalArgumentException("That action does not take a reply")
        val results = Bundle().apply { inputs.forEach { putCharSequence(it.resultKey, text) } }
        val intent = Intent().addFlags(Intent.FLAG_RECEIVER_FOREGROUND)
        RemoteInput.addResultsToIntent(inputs, intent, results)
        sendAction(action, intent)
        log.info("Sent a reply through ${packageOf(key)}")
    }

    private fun sendAction(action: Notification.Action, fillIn: Intent?) {
        val pendingIntent = action.actionIntent ?: throw IllegalArgumentException("Action has no target")
        if (Build.VERSION.SDK_INT >= 34) {
            val options = ActivityOptions.makeBasic()
                .setPendingIntentBackgroundActivityStartMode(ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED)
                .toBundle()
            pendingIntent.send(context, 0, fillIn, null, null, null, options)
        } else {
            pendingIntent.send(context, 0, fillIn)
        }
    }

    private fun findAction(key: String, index: Int): Notification.Action {
        val listener = service ?: throw SecurityException("Notification access is off")
        val sbn = listener.getActiveNotifications(arrayOf(key))?.firstOrNull() ?: throw NoSuchElementException("That notification is gone")
        return sbn.notification.actions?.getOrNull(index) ?: throw NoSuchElementException("No such action")
    }

    private fun packageOf(key: String) = key.split('|').getOrNull(1) ?: "app"

    private fun map(sbn: StatusBarNotification): PhoneNotification? {
        if (sbn.packageName == context.packageName) return null
        val n = sbn.notification
        if (sbn.isOngoing || n.flags and Notification.FLAG_FOREGROUND_SERVICE != 0) return null
        if (n.flags and Notification.FLAG_GROUP_SUMMARY != 0) return null
        if (n.category == Notification.CATEGORY_CALL || n.category == Notification.CATEGORY_MISSED_CALL) return null
        if (n.category == Notification.CATEGORY_TRANSPORT || n.category == Notification.CATEGORY_PROGRESS) return null
        if (sbn.packageName == dialerPackage() && n.category != Notification.CATEGORY_MESSAGE) return null
        if (isSilent(sbn)) return null

        val extras = n.extras
        val messaging = NotificationCompat.MessagingStyle.extractMessagingStyleFromNotification(n)
        val title = (messaging?.conversationTitle ?: extras.getCharSequence(Notification.EXTRA_TITLE))?.toString()
        val text = messaging?.messages?.takeLast(4)?.joinToString("\n") { m ->
            val sender = m.person?.name
            if (messaging.isGroupConversation && sender != null) "$sender: ${m.text}" else m.text.toString()
        } ?: (extras.getCharSequence(Notification.EXTRA_BIG_TEXT) ?: extras.getCharSequence(Notification.EXTRA_TEXT)
            ?: extras.getCharSequenceArray(Notification.EXTRA_TEXT_LINES)?.joinToString("\n"))?.toString()
        if (title.isNullOrBlank() && text.isNullOrBlank()) return null

        val actions = n.actions.orEmpty().mapIndexedNotNull { index, action ->
            val label = action.title?.toString()?.takeIf { it.isNotBlank() } ?: return@mapIndexedNotNull null
            NotificationAction(index, label, isReply = action.remoteInputs?.any { it.allowFreeFormInput } == true)
        }.take(4)

        return PhoneNotification(
            key = sbn.key,
            packageName = sbn.packageName,
            appName = appName(sbn.packageName),
            title = title,
            text = text,
            subText = extras.getCharSequence(Notification.EXTRA_SUB_TEXT)?.toString(),
            time = sbn.postTime,
            largeIcon = largeIcon(n),
            actions = actions,
            clearable = sbn.isClearable,
            category = n.category,
            fromSmsApp = sbn.packageName == Telephony.Sms.getDefaultSmsPackage(context),
        )
    }

    private fun isSilent(sbn: StatusBarNotification): Boolean {
        val listener = service ?: return false
        val ranking = NotificationListenerService.Ranking()
        return try {
            listener.currentRanking.getRanking(sbn.key, ranking) && ranking.importance <= NotificationManager.IMPORTANCE_MIN
        } catch (e: Exception) {
            false
        }
    }

    private fun dialerPackage(): String? = try {
        context.getSystemService(TelecomManager::class.java).defaultDialerPackage
    } catch (e: Exception) {
        null
    }

    private fun appName(packageName: String): String = try {
        val pm = context.packageManager
        pm.getApplicationLabel(pm.getApplicationInfo(packageName, 0)).toString()
    } catch (e: Exception) {
        packageName
    }

    fun appIcon(packageName: String): String? {
        iconCache.get(packageName)?.let { return it }
        return try {
            encodePng(context.packageManager.getApplicationIcon(packageName), 64)?.also { iconCache.put(packageName, it) }
        } catch (e: Exception) {
            null
        }
    }

    private fun largeIcon(n: Notification): String? = try {
        n.getLargeIcon()?.loadDrawable(context)?.let { encodePng(it, 96) }
    } catch (e: Exception) {
        null
    }

    private fun encodePng(drawable: Drawable, size: Int): String? {
        val bitmap = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        drawable.setBounds(0, 0, size, size)
        drawable.draw(canvas)
        val out = ByteArrayOutputStream()
        if (!bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)) return null
        bitmap.recycle()
        return Base64.encodeToString(out.toByteArray(), Base64.NO_WRAP)
    }
}
