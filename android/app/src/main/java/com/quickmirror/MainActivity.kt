package com.quickmirror

import android.app.Activity
import android.os.Build
import android.content.pm.PackageManager
import android.Manifest
import android.app.AlertDialog
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Intent
import android.net.ConnectivityManager
import android.os.Bundle
import android.provider.Settings
import android.text.InputFilter
import android.text.InputType
import android.view.Gravity
import android.widget.Button
import android.widget.EditText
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
        root.addView(button("Set / change PIN") { pinDialog() })
        root.addView(button("Keep Wireless debugging on: on / off") {
            WifiGuard.set(this, !WifiGuard.enabled(this)); refresh()
        })
        root.addView(button("Refresh") { refresh() })

        root.addView(TextView(this).apply {
            textSize = 14f
            setPadding(0, dp(32), 0, 0)
            text = "How to connect:\n" +
                "1. Turn on USB debugging (Developer options).\n" +
                "2. USB: plug into the PC and tap Allow.\n" +
                "3. Wi-Fi: turn on Wireless debugging, then in the PC app click " +
                "\"Pair by QR\" and scan it from Wireless debugging > Pair device with QR code.\n" +
                "4. Set a PIN here, then click \"Trust phone\" in the PC app and enter it."
            gravity = Gravity.START
        })
        setContentView(root)
        WifiWatcher.register(this)
        WifiGuard.apply(this)
        if (Build.VERSION.SDK_INT >= 33 &&
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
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
            "Wireless debugging: ${if (wifi) "ON" else "off"}\n" +
            "PIN: ${if (Pin.isSet(this)) "set" else "NOT SET"}\n" +
            "Keep Wireless debugging on: ${if (WifiGuard.enabled(this)) "ON" else "off"}\n" +
            "Auto re-enable on Wi-Fi change: ${if (WifiWatcher.canToggle(this)) "ON" else "off (click Trust phone on the PC)"}"
    }

    private fun pinDialog() {
        fun field(h: String) = EditText(this).apply {
            hint = h
            inputType = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD
            filters = arrayOf(InputFilter.LengthFilter(8))
        }
        val hadPin = Pin.isSet(this)
        val oldPin = field("Current PIN")
        val newPin = field("New PIN (4-8 digits)")
        val box = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(24), dp(8), dp(24), 0)
            if (hadPin) addView(oldPin)
            addView(newPin)
        }
        AlertDialog.Builder(this).setTitle("PIN").setView(box)
            .setPositiveButton("Save") { _, _ ->
                val n = newPin.text.toString()
                when {
                    n.length !in 4..8 -> toast("PIN must be 4-8 digits")
                    hadPin && Pin.verify(this, oldPin.text.toString()) != "ok" -> toast("Wrong current PIN")
                    else -> { Pin.set(this, n); toast("PIN saved"); refresh() }
                }
            }
            .setNegativeButton("Cancel", null).show()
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
