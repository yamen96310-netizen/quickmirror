package com.quickmirror

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.database.ContentObserver
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.provider.Settings

/** On/off switch (default on) and start/stop of the guard service. */
object WifiGuard {
    private fun prefs(c: Context) = c.getSharedPreferences("guard", Context.MODE_PRIVATE)

    fun enabled(c: Context) = prefs(c).getBoolean("on", true)

    fun set(c: Context, on: Boolean) {
        prefs(c).edit().putBoolean("on", on).apply()
        apply(c)
    }

    /** Starts the service when it should run (switch on + permission granted), else stops it. */
    fun apply(c: Context) {
        val i = Intent(c, WifiGuardService::class.java)
        if (enabled(c) && WifiWatcher.canToggle(c)) {
            try { c.startForegroundService(i) } catch (_: Exception) { }
        } else {
            c.stopService(i)
        }
    }
}

/**
 * Keeps Wireless debugging switched on. Android turns it off on network changes (Wi-Fi switch, VPN on/off...),
 * so this watches the setting itself and the networks, and switches it back on while the phone is on Wi-Fi.
 */
class WifiGuardService : Service() {
    private val handler = Handler(Looper.getMainLooper())
    private var observer: ContentObserver? = null
    private val callbacks = mutableListOf<ConnectivityManager.NetworkCallback>()
    private var lastTry = 0L

    private val tick = object : Runnable {
        override fun run() { ensureOn(); handler.postDelayed(this, 30_000) }
    }

    override fun onBind(i: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(
            NotificationChannel("guard", "Wireless debugging", NotificationManager.IMPORTANCE_MIN))
        val n = Notification.Builder(this, "guard")
            .setSmallIcon(android.R.drawable.stat_notify_sync)
            .setContentTitle("QuickMirror")
            .setContentText("Keeping Wireless debugging on")
            .setOngoing(true)
            .build()
        if (Build.VERSION.SDK_INT >= 34) {
            startForeground(1, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE)
        } else {
            startForeground(1, n)
        }

        // 1) Whenever the setting changes (Android switching it off).
        observer = object : ContentObserver(handler) {
            override fun onChange(selfChange: Boolean) { ensureOn() }
        }
        contentResolver.registerContentObserver(Settings.Global.getUriFor("adb_wifi_enabled"), false, observer!!)

        // 2) Whenever any network (Wi-Fi or VPN) appears, disappears or changes.
        val cm = getSystemService(ConnectivityManager::class.java)
        fun newCallback() = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) { ensureOn() }
            override fun onLost(network: Network) { ensureOn() }
            override fun onCapabilitiesChanged(network: Network, caps: NetworkCapabilities) { ensureOn() }
        }
        val all = newCallback()
        val vpn = newCallback()
        callbacks += listOf(all, vpn)   // one callback object cannot be registered twice
        cm.registerNetworkCallback(NetworkRequest.Builder().build(), all)
        cm.registerNetworkCallback(
            NetworkRequest.Builder()
                .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
                .addTransportType(NetworkCapabilities.TRANSPORT_VPN).build(), vpn)

        // 3) Safety net.
        handler.postDelayed(tick, 5_000)
        ensureOn()
    }

    private fun ensureOn() {
        if (!WifiGuard.enabled(this) || !WifiWatcher.canToggle(this)) return
        val on = try { Settings.Global.getInt(contentResolver, "adb_wifi_enabled", 0) == 1 } catch (_: Exception) { false }
        if (on || !WifiWatcher.onWifi(this)) return
        val now = System.currentTimeMillis()
        if (now - lastTry < 4_000) return   // avoid fighting Android in a tight loop
        lastTry = now
        handler.postDelayed({ WifiWatcher.enableWirelessDebugging(this) }, 1_500)
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int) = START_STICKY

    override fun onDestroy() {
        handler.removeCallbacksAndMessages(null)
        observer?.let { contentResolver.unregisterContentObserver(it) }
        val cm = getSystemService(ConnectivityManager::class.java)
        callbacks.forEach { try { cm.unregisterNetworkCallback(it) } catch (_: Exception) { } }
        super.onDestroy()
    }
}
