package com.quickmirror

import android.content.ContentProvider
import android.content.ContentValues
import android.database.Cursor
import android.net.Uri
import android.os.Binder
import android.os.Bundle
import android.os.Process

/**
 * Lets the PC app check the PIN over adb:
 *   adb shell content call --uri content://com.quickmirror.pin --method verify --arg 1234
 * Only the adb shell (uid 2000), root, or this app itself may call it.
 */
class PinProvider : ContentProvider() {
    override fun onCreate() = true

    override fun call(method: String, arg: String?, extras: Bundle?): Bundle? {
        val uid = Binder.getCallingUid()
        if (uid != 2000 && uid != 0 && uid != Process.myUid()) return null
        val c = context ?: return null
        val out = Bundle()
        when (method) {
            "status" -> out.putString("result", if (Pin.isSet(c)) "set" else "notset")
            "verify" -> out.putString("result", Pin.verify(c, arg ?: ""))
            else -> return null
        }
        return out
    }

    override fun query(uri: Uri, projection: Array<out String>?, selection: String?,
                       selectionArgs: Array<out String>?, sortOrder: String?): Cursor? = null
    override fun getType(uri: Uri): String? = null
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun delete(uri: Uri, selection: String?, selectionArgs: Array<out String>?) = 0
    override fun update(uri: Uri, values: ContentValues?, selection: String?,
                        selectionArgs: Array<out String>?) = 0
}
