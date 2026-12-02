package com.quickmirror

import android.Manifest
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.provider.Settings

/**
 * Android switches Wireless debugging off when the Wi-Fi network changes.
 * With WRITE_SECURE_SETTINGS (granted once by the PC app over USB) we switch it back on.
 */
object WifiWatcher {
    fun canToggle(c: Context) =
        c.checkSelfPermission(Manifest.permission.WRITE_SECURE_SETTINGS) == PackageManager.PERMISSION_GRANTED

    /** Delivers Wi-Fi network events to WifiReceiver even when the app is not running. */
    fun register(c: Context) {
        val cm = c.getSystemService(ConnectivityManager::class.java)
        val req = NetworkRequest.Builder()
            .addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build()
        val pi = PendingIntent.getBroadcast(
            c, 1, Intent(c, WifiReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE)
        cm.registerNetworkCallback(req, pi)
        // VPN turning on/off also makes Android switch Wireless debugging off.
        val vpnReq = NetworkRequest.Builder()
            .removeCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN)
            .addTransportType(NetworkCapabilities.TRANSPORT_VPN).build()
        val vpnPi = PendingIntent.getBroadcast(
            c, 2, Intent(c, WifiReceiver::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_MUTABLE)
        cm.registerNetworkCallback(vpnReq, vpnPi)
    }

    /** True if a Wi-Fi network is connected, even when a VPN is the active network. */
    @Suppress("DEPRECATION")
    fun onWifi(c: Context): Boolean {
        val cm = c.getSystemService(ConnectivityManager::class.java)
        return cm.allNetworks.any { n ->
            cm.getNetworkCapabilities(n)?.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) == true
        }
    }

    fun enableWirelessDebugging(c: Context) {
        try { Settings.Global.putInt(c.contentResolver, "adb_wifi_enabled", 1) }
        catch (_: SecurityException) { }
    }
}

class WifiReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        if (!WifiWatcher.canToggle(c)) return
        val pending = goAsync()
        Thread {
            try {
                // Android may turn it off just after the network settles, so set it a few times.
                for (delay in longArrayOf(1500, 2500, 3500)) {
                    Thread.sleep(delay)
                    if (WifiWatcher.onWifi(c)) WifiWatcher.enableWirelessDebugging(c)
                }
            } finally { pending.finish() }
        }.start()
    }
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(c: Context, i: Intent) {
        WifiWatcher.register(c)
        WifiGuard.apply(c)
        if (WifiWatcher.canToggle(c) && WifiWatcher.onWifi(c)) WifiWatcher.enableWirelessDebugging(c)
    }
}
