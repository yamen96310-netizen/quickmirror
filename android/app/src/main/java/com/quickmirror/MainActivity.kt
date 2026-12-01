package com.quickmirror

import android.app.Activity
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.net.ConnectivityManager
import android.os.Bundle
import android.provider.Settings
import android.view.Gravity
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView
import android.widget.Toast
import java.net.Inet4Address

class MainActivity : Activity() {

    private lateinit var status: TextView
    private lateinit var ipText: TextView

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(24), dp(48), dp(24), dp(24))
        }

        root.addView(TextView(this).apply { text = "QuickMirror"; textSize = 28f })
        ipText = TextView(this).apply { textSize = 20f; setPadding(0, dp(24), 0, dp(8)) }
        status = TextView(this).apply { textSize = 15f; setPadding(0, 0, 0, dp(24)) }
        root.addView(ipText)
        root.addView(status)

        root.addView(button("Open Developer options") {
            startActivity(Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS))
        })
        root.addView(button("Copy IP address") {
            val ip = wifiIp()
            if (ip == null) toast("Not on Wi-Fi") else {
                getSystemService(ClipboardManager::class.java)
                    .setPrimaryClip(ClipData.newPlainText("ip", ip))
                toast("Copied $ip")
            }
        })
        root.addView(button("Refresh") { refresh() })

        root.addView(TextView(this).apply {
            textSize = 14f
            setPadding(0, dp(32), 0, 0)
            text = "How to connect:\n" +
                "1. Turn on USB debugging (Developer options).\n" +
                "2. USB: plug into the PC and tap Allow.\n" +
                "3. Wi-Fi: turn on Wireless debugging, then in the PC app click " +
                "\"Pair by QR\" and scan it from Wireless debugging > Pair device with QR code."
            gravity = Gravity.START
        })
        setContentView(root)
    }

    override fun onResume() {
        super.onResume()
        refresh()
    }

    private fun refresh() {
        val ip = wifiIp()
        ipText.text = "Wi-Fi IP: ${ip ?: "not connected"}"
        val usb = Settings.Global.getInt(contentResolver, Settings.Global.ADB_ENABLED, 0) == 1
        val wifi = Settings.Global.getInt(contentResolver, "adb_wifi_enabled", 0) == 1
        status.text = "USB debugging: ${if (usb) "ON" else "off"}\n" +
            "Wireless debugging: ${if (wifi) "ON" else "off"}"
    }

    private fun wifiIp(): String? {
        val cm = getSystemService(ConnectivityManager::class.java)
        val net = cm.activeNetwork ?: return null
        val lp = cm.getLinkProperties(net) ?: return null
        return lp.linkAddresses.map { it.address }
            .firstOrNull { it is Inet4Address && !it.isLoopbackAddress }?.hostAddress
    }

    private fun button(label: String, onClick: () -> Unit) = Button(this).apply {
        text = label
        setOnClickListener { onClick() }
    }

    private fun toast(s: String) = Toast.makeText(this, s, Toast.LENGTH_SHORT).show()
    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()
}
