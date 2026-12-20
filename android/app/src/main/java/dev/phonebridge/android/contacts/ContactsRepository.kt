package dev.phonebridge.android.contacts

import android.Manifest
import android.content.ContentUris
import android.content.Context
import android.net.Uri
import android.provider.ContactsContract
import android.provider.ContactsContract.CommonDataKinds.Phone
import android.util.Base64
import android.util.LruCache
import dev.phonebridge.android.core.Permissions
import dev.phonebridge.protocol.Contact
import dev.phonebridge.protocol.ContactPhone

/** Looks up caller names and photos, and lists contacts for the PC's dialer. */
class ContactsRepository(private val context: Context) {
    data class Match(val contactId: String?, val name: String?, val photo: String?)

    private class Cached(val match: Match, val at: Long)

    private val cache = LruCache<String, Cached>(256)

    private val allowed get() = Permissions.has(context, Manifest.permission.READ_CONTACTS)

    fun nameFor(number: String?): String? = lookup(number, withPhoto = false).name

    fun lookup(number: String?, withPhoto: Boolean): Match {
        if (number.isNullOrBlank() || !allowed) return EMPTY
        val key = "$number|$withPhoto"
        cache.get(key)?.takeIf { System.currentTimeMillis() - it.at < CACHE_MS }?.let { return it.match }
        val match = try {
            query(number, withPhoto)
        } catch (e: Exception) {
            EMPTY
        }
        cache.put(key, Cached(match, System.currentTimeMillis()))
        return match
    }

    private fun query(number: String, withPhoto: Boolean): Match {
        val uri = Uri.withAppendedPath(ContactsContract.PhoneLookup.CONTENT_FILTER_URI, Uri.encode(number))
        val projection = arrayOf(
            ContactsContract.PhoneLookup._ID,
            ContactsContract.PhoneLookup.DISPLAY_NAME,
            ContactsContract.PhoneLookup.PHOTO_THUMBNAIL_URI,
        )
        context.contentResolver.query(uri, projection, null, null, null)?.use { c ->
            if (!c.moveToFirst()) return EMPTY
            val id = c.getLong(0).toString()
            val name = c.getString(1)
            val photo = if (withPhoto) c.getString(2)?.let { readBase64(Uri.parse(it)) } else null
            return Match(id, name, photo)
        }
        return EMPTY
    }

    fun all(): List<Contact> {
        if (!allowed) throw SecurityException("READ_CONTACTS not granted")
        val byId = LinkedHashMap<String, MutableContact>()
        val projection = arrayOf(Phone.CONTACT_ID, Phone.DISPLAY_NAME_PRIMARY, Phone.NUMBER, Phone.NORMALIZED_NUMBER, Phone.TYPE, Phone.LABEL, Phone.STARRED, Phone.PHOTO_THUMBNAIL_URI)
        context.contentResolver.query(Phone.CONTENT_URI, projection, null, null, "${Phone.DISPLAY_NAME_PRIMARY} COLLATE NOCASE ASC")?.use { c ->
            while (c.moveToNext()) {
                val id = c.getLong(0).toString()
                val name = c.getString(1) ?: continue
                val number = c.getString(2) ?: continue
                val normalized = c.getString(3) ?: number.filter { it.isDigit() || it == '+' }
                val label = Phone.getTypeLabel(context.resources, c.getInt(4), c.getString(5))?.toString()
                val contact = byId.getOrPut(id) { MutableContact(id, name, c.getInt(6) == 1, c.getString(7) != null) }
                if (contact.seen.add(normalized)) contact.numbers += ContactPhone(number, label)
            }
        }
        return byId.values.map { Contact(it.id, it.name, it.numbers, it.starred, it.hasPhoto) }
    }

    fun photo(contactId: String): String? {
        if (!allowed) throw SecurityException("READ_CONTACTS not granted")
        val uri = ContentUris.withAppendedId(ContactsContract.Contacts.CONTENT_URI, contactId.toLongOrNull() ?: return null)
        return ContactsContract.Contacts.openContactPhotoInputStream(context.contentResolver, uri, false)?.use {
            Base64.encodeToString(it.readBytes(), Base64.NO_WRAP)
        }
    }

    private fun readBase64(uri: Uri): String? = try {
        context.contentResolver.openInputStream(uri)?.use { Base64.encodeToString(it.readBytes(), Base64.NO_WRAP) }
    } catch (e: Exception) {
        null
    }

    private class MutableContact(val id: String, val name: String, val starred: Boolean, val hasPhoto: Boolean) {
        val numbers = mutableListOf<ContactPhone>()
        val seen = mutableSetOf<String>()
    }

    private companion object {
        val EMPTY = Match(null, null, null)
        const val CACHE_MS = 5 * 60 * 1000L
    }
}
