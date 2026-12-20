package dev.phonebridge.android.core

import android.content.Context

class AppPrefs(context: Context) {
    private val prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE)

    /** Whether the background connection should run (and start after reboot). */
    var serviceEnabled: Boolean
        get() = prefs.getBoolean("serviceEnabled", true)
        set(value) = prefs.edit().putBoolean("serviceEnabled", value).apply()

    var forwardNotifications: Boolean
        get() = prefs.getBoolean("forwardNotifications", true)
        set(value) = prefs.edit().putBoolean("forwardNotifications", value).apply()
}
