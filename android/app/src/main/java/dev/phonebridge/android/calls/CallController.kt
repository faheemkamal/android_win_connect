package dev.phonebridge.android.calls

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioManager
import android.net.Uri
import android.os.Bundle
import android.telecom.TelecomManager
import dev.phonebridge.android.core.AppLog
import dev.phonebridge.android.core.Permissions

/**
 * Call actions requested by the PC. Every Telecom call is preceded by [require], which throws a
 * SecurityException when the permission is missing (lint cannot see through it, hence the
 * MissingPermission suppressions). Uses the Telecom APIs available to normal apps (ANSWER_PHONE_CALLS,
 * CALL_PHONE). Hold, keypad tones and moving audio are done by Windows over Bluetooth instead,
 * because Android only gives full in-call control to system or default-dialer apps.
 */
class CallController(private val context: Context, private val log: AppLog) {
    private val telecom get() = context.getSystemService(TelecomManager::class.java)
    private val audio get() = context.getSystemService(AudioManager::class.java)

    /** Number of the last call the PC asked us to dial, so the outgoing call can show it. */
    @Volatile
    var pendingDial: Pair<String, Long>? = null
        private set

    @SuppressLint("MissingPermission")
    @Suppress("DEPRECATION")
    fun answer() {
        require(Manifest.permission.ANSWER_PHONE_CALLS)
        telecom.acceptRingingCall()
        log.info("Answered the ringing call (requested by PC)")
    }

    @SuppressLint("MissingPermission")
    @Suppress("DEPRECATION")
    fun reject(): Boolean {
        require(Manifest.permission.ANSWER_PHONE_CALLS)
        return telecom.endCall().also { log.info("Declined the ringing call (requested by PC): $it") }
    }

    @SuppressLint("MissingPermission")
    @Suppress("DEPRECATION")
    fun hangUp(): Boolean {
        require(Manifest.permission.ANSWER_PHONE_CALLS)
        return telecom.endCall().also { log.info("Ended the call (requested by PC): $it") }
    }

    @SuppressLint("MissingPermission")
    fun dial(number: String) {
        require(Manifest.permission.CALL_PHONE)
        val clean = number.filter { it.isDigit() || it in "+*#,;" }
        if (clean.isEmpty()) throw IllegalArgumentException("Empty number")
        pendingDial = clean to System.currentTimeMillis()
        telecom.placeCall(Uri.fromParts("tel", clean, null), Bundle())
        log.info("Dialing $clean (requested by PC)")
    }

    /** Best effort: works on most phones, but the dialer may override it. */
    fun mute(muted: Boolean) {
        audio.isMicrophoneMute = muted
    }

    fun takePendingDial(maxAgeMs: Long = 60_000): String? {
        val pending = pendingDial ?: return null
        pendingDial = null
        return pending.first.takeIf { System.currentTimeMillis() - pending.second < maxAgeMs }
    }

    private fun require(permission: String) {
        if (!Permissions.has(context, permission)) throw SecurityException("$permission not granted")
    }
}
