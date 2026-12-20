package dev.phonebridge.android.core

import android.Manifest
import android.content.ComponentName
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.core.content.ContextCompat
import dev.phonebridge.android.notifications.NotificationMirrorService

/** Permission groups the setup screen asks for, and quick checks used everywhere else. */
object Permissions {
    val CALLS = listOf(
        Manifest.permission.READ_PHONE_STATE,
        Manifest.permission.READ_CALL_LOG,
        Manifest.permission.CALL_PHONE,
        Manifest.permission.ANSWER_PHONE_CALLS,
        Manifest.permission.READ_CONTACTS,
    )
    val SMS = listOf(
        Manifest.permission.READ_SMS,
        Manifest.permission.RECEIVE_SMS,
        Manifest.permission.SEND_SMS,
    )
    val BLUETOOTH = if (Build.VERSION.SDK_INT >= 31) listOf(Manifest.permission.BLUETOOTH_CONNECT) else emptyList()
    val POST_NOTIFICATIONS = if (Build.VERSION.SDK_INT >= 33) listOf(Manifest.permission.POST_NOTIFICATIONS) else emptyList()

    fun has(context: Context, permission: String) =
        ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    fun hasAll(context: Context, permissions: List<String>) = permissions.all { has(context, it) }

    fun notificationAccess(context: Context): Boolean {
        val flat = Settings.Secure.getString(context.contentResolver, "enabled_notification_listeners") ?: return false
        val mine = ComponentName(context, NotificationMirrorService::class.java)
        return flat.split(':').mapNotNull(ComponentName::unflattenFromString).any { it == mine }
    }

    fun ignoringBatteryOptimizations(context: Context): Boolean =
        context.getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(context.packageName)

    /** The permission map reported to the PC in `status`. */
    fun summary(context: Context): Map<String, Boolean> = mapOf(
        "calls" to hasAll(context, listOf(Manifest.permission.READ_PHONE_STATE, Manifest.permission.ANSWER_PHONE_CALLS, Manifest.permission.CALL_PHONE)),
        "callerId" to hasAll(context, listOf(Manifest.permission.READ_CALL_LOG, Manifest.permission.READ_CONTACTS)),
        "contacts" to has(context, Manifest.permission.READ_CONTACTS),
        "callLog" to has(context, Manifest.permission.READ_CALL_LOG),
        "sms" to hasAll(context, SMS),
        "notifications" to notificationAccess(context),
    )
}
