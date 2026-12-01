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
