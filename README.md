# QuickMirror

Mirror your Android phone on Windows 11 with one click, over USB or Wi-Fi.
Windows app (WPF, .NET 8) + tiny Android helper app. Uses adb and scrcpy (Apache 2.0, Genymobile).

## Use it
1. Download `QuickMirror-win.zip` and `QuickMirror-debug.apk` from Releases.
2. Unzip, run `QuickMirror.exe`.
3. **USB:** enable USB debugging, plug in, accept the prompt, click **Mirror**.
4. **Wi-Fi (cable once):** with USB connected click **Switch to Wi-Fi**, then unplug.
5. **Wi-Fi (no cable, Android 11+):** click **Pair by QR**, then on the phone:
   Developer options > Wireless debugging > Pair device with QR code.

Saved Wi-Fi devices reconnect automatically at startup.

## Connect through this PC's hotspot (no cable, no router)
Click **PC hotspot > Start PC hotspot**, then scan the QR with the phone camera to join it.
QuickMirror keeps looking for the phone and connects. After a Wi-Fi change the phone app turns
Wireless debugging back on by itself (after the one-time **Trust phone** step below).
Turning a VPN on or off on the PC can drop the hotspot; QuickMirror then says so, and **Start PC hotspot** brings it back.
Needs a Wi-Fi adapter that can host a hotspot, and this PC online (Ethernet is best).
If Windows' own Mobile hotspot doesn't work on this PC, QuickMirror falls back to the older hosted-network
hotspot plus Internet Connection Sharing (one admin approval; it stays on until you click Stop or restart).
First time with a phone: **Pair by QR**, then **Trust phone**.

## Phone not found?
**Refresh** looks for the phone with mDNS, then scans the PC's networks for it. If that fails, click **Connect by IP**
and type the IP shown in the phone app (the Wireless debugging port is found automatically). The phone must have
Wireless debugging ON and have been paired with this PC once (**Pair by QR**).

## Trusted phones (PIN)
1. In the phone app tap **Set / change PIN**.
2. In the PC app select the phone and click **Trust phone**, enter the PIN.
Only trusted phones can be mirrored, get files, or switch to Wi-Fi. Unknown phones show "NOT TRUSTED".
Trusting also grants the phone app permission to turn Wireless debugging back on after a Wi-Fi change.
A small background service (a notification shows while it runs) keeps it on, also after a VPN is turned on/off.
Use **Keep Wireless debugging on** in the phone app to switch this off.
Xiaomi/HyperOS: turn on Developer options > **USB debugging (Security settings)** first, and allow
QuickMirror to autostart and run without battery restrictions.

## Build locally
Windows (Visual Studio 2022 or `dotnet` SDK 8 on Win11):
```
pwsh third_party/get-tools.ps1 windows/tools
dotnet run --project windows
```
Android: open `android/` in Android Studio, or `gradle -p android assembleDebug`.

## Release
Push a tag: `git tag v0.1.0 && git push --tags`. Both workflows attach their files to a GitHub Release.

## Notes
- Phone and PC must be on the same network for Wi-Fi mode.
- Some phones need an OEM USB driver on Windows.
- Android cannot turn on USB/Wireless debugging by itself; the helper app opens the right screen.
