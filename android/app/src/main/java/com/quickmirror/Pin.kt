package com.quickmirror

import android.content.Context
import java.security.MessageDigest
import java.security.SecureRandom

/** PIN stored as salted hash. 5 wrong tries lock verification for 5 minutes. */
object Pin {
    private const val MAX_FAILS = 5
    private const val LOCK_MS = 5 * 60_000L

    private fun prefs(c: Context) = c.getSharedPreferences("pin", Context.MODE_PRIVATE)

    fun isSet(c: Context) = prefs(c).contains("hash")

    fun set(c: Context, pin: String) {
        val salt = ByteArray(16).also { SecureRandom().nextBytes(it) }
        prefs(c).edit()
            .putString("salt", salt.toHex())
            .putString("hash", hash(salt, pin).toHex())
            .putInt("fails", 0)
            .putLong("lockUntil", 0)
            .commit()
    }

    /** Returns "ok", "bad", "locked" or "notset". */
    @Synchronized
    fun verify(c: Context, pin: String): String {
        val p = prefs(c)
        val stored = p.getString("hash", null) ?: return "notset"
        if (System.currentTimeMillis() < p.getLong("lockUntil", 0)) return "locked"
        val salt = (p.getString("salt", "") ?: "").hexToBytes()
        if (MessageDigest.isEqual(hash(salt, pin), stored.hexToBytes())) {
            p.edit().putInt("fails", 0).commit()
            return "ok"
        }
        val fails = p.getInt("fails", 0) + 1
        val e = p.edit()
        if (fails >= MAX_FAILS) {
            e.putInt("fails", 0).putLong("lockUntil", System.currentTimeMillis() + LOCK_MS)
        } else {
            e.putInt("fails", fails)
        }
        e.commit()
        return "bad"
    }

    private fun hash(salt: ByteArray, pin: String): ByteArray =
        MessageDigest.getInstance("SHA-256").digest(salt + pin.toByteArray())

    private fun ByteArray.toHex() = joinToString("") { "%02x".format(it) }
    private fun String.hexToBytes() = chunked(2).map { it.toInt(16).toByte() }.toByteArray()
}
