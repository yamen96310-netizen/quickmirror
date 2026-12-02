using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace QuickMirror.Services;

public record HotspotInfo(string Ssid, string Password);

/// <summary>Starts/stops the Windows Mobile Hotspot so the phone can join this PC's Wi-Fi.</summary>
public class HotspotService
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickMirror", "hotspot.json");

    /// <summary>True only if QuickMirror turned the hotspot on (we never switch off a hotspot the user started).</summary>
    public bool StartedByUs { get; private set; }

    /// <summary>Name/password QuickMirror uses. Created once and kept in %AppData%\QuickMirror\hotspot.json.</summary>
    public static HotspotInfo LoadSettings()
    {
        try
        {
            var s = JsonSerializer.Deserialize<HotspotInfo>(File.ReadAllText(FilePath));
            if (s != null && s.Ssid.Length > 0 && s.Password.Length >= 8) return s;
        }
        catch { }
        var created = new HotspotInfo(
            "QuickMirror-" + RandomNumberGenerator.GetInt32(1000, 9999),
            RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 10));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(created));
        }
        catch { }
        return created;
    }

    private static NetworkOperatorTetheringManager? Manager()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile()
                      ?? NetworkInformation.GetConnectionProfiles().FirstOrDefault();
        return profile == null ? null : NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
    }

    private bool _legacy;

    /// <summary>
    /// Starts the hotspot: Windows' Mobile hotspot first, and if this PC can't do that, the older
    /// "hosted network" (needs one admin approval).
    /// </summary>
    public async Task<(HotspotInfo? Info, string? Error)> StartAsync(HotspotInfo wanted, Action<string>? progress = null)
    {
        var (info, error) = await StartModernAsync(wanted);
        if (info != null) return (info, null);

        progress?.Invoke("Windows' own hotspot is not available on this PC. Trying the legacy hotspot - please approve the admin prompt...");
        var (info2, error2) = await StartLegacyAsync(wanted);
        if (info2 != null) return (info2, null);
        return (null, $"Windows hotspot: {error}\nLegacy hotspot: {error2}");
    }

    /// <summary>Starts the hotspot. If one is already on, returns its current name and password instead.</summary>
    private async Task<(HotspotInfo? Info, string? Error)> StartModernAsync(HotspotInfo wanted)
    {
        try
        {
            var m = Manager();
            if (m == null)
                return (null, "No network connection found. Connect this PC to the internet first (Ethernet works best), then try again.");

            if (m.TetheringOperationalState == TetheringOperationalState.On)
            {
                var cur = m.GetCurrentAccessPointConfiguration();
                return (new HotspotInfo(cur.Ssid, cur.Passphrase), null);
            }

            var cfg = new NetworkOperatorTetheringAccessPointConfiguration
            {
                Ssid = wanted.Ssid,
                Passphrase = wanted.Password
            };
            await m.ConfigureAccessPointAsync(cfg);
            var r = await m.StartTetheringAsync();
            if (r.Status != TetheringOperationStatus.Success)
                return (null, $"Windows could not start the hotspot ({r.Status}). {r.AdditionalErrorMessage} " +
                              "You can also turn on Mobile hotspot in Windows settings and click Start again.");
            StartedByUs = true;
            return (wanted, null);
        }
        catch (Exception ex)
        {
            return (null, Describe(ex));
        }
    }

    private static string Describe(Exception ex)
        => ex.GetType().Name + (string.IsNullOrWhiteSpace(ex.Message) ? $" (0x{ex.HResult:X8})" : ": " + ex.Message);

    // ---------- legacy "hosted network" + Internet Connection Sharing (DHCP for the phone) ----------
    private async Task<(HotspotInfo? Info, string? Error)> StartLegacyAsync(HotspotInfo w)
    {
        if (!Regex.IsMatch(w.Ssid, @"^[A-Za-z0-9._-]{1,32}$") || !Regex.IsMatch(w.Password, @"^[A-Za-z0-9._-]{8,63}$"))
            return (null, "The hotspot name or password has unsupported characters.");
        var err = await RunLegacyAsync("start", w);
        if (err != null) return (null, err);
        StartedByUs = true;
        _legacy = true;
        return (w, null);
    }

    /// <summary>Runs the helper in an elevated PowerShell. Returns null on success, else an error text.</summary>
    private static async Task<string?> RunLegacyAsync(string action, HotspotInfo w)
    {
        // Passed with -EncodedCommand so no script file exists on disk that could be swapped before it runs as admin.
        var script = $"$Action='{action}'; $Ssid='{w.Ssid}'; $Key='{w.Password}'\n" + LegacyScript;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            Verb = "runas",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        try
        {
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await p.WaitForExitAsync(cts.Token);
            return p.ExitCode switch
            {
                0 => null,
                10 => "To share Wi-Fi with the phone, this PC needs an active internet connection (Ethernet or Wi-Fi).",
                11 => "Windows refused to start the hosted network. This Wi-Fi adapter may not support it.",
                12 => "Internet sharing failed. Check that the \"Internet Connection Sharing\" service is not disabled.",
                13 => "The hosted network adapter did not appear.",
                var c => $"The helper failed (code {c})."
            };
        }
        catch (Win32Exception) { return "Admin approval was declined."; }
        catch (OperationCanceledException) { return "The helper timed out."; }
        catch (Exception ex) { return Describe(ex); }
    }

    // Exit codes: 0 ok, 10 no internet to share, 11 netsh failed, 12 sharing failed, 13 adapter missing.
    private const string LegacyScript = @"
try {
  if ($Action -eq 'stop') {
    try {
      Start-Service SharedAccess -ErrorAction SilentlyContinue
      $s = New-Object -ComObject HNetCfg.HNetShare
      foreach ($c in $s.EnumEveryConnection) {
        $cfg = $s.INetSharingConfigurationForINetConnection.Invoke($c)
        if ($cfg.SharingEnabled) { $cfg.DisableSharing() }
      }
    } catch { }
    netsh wlan stop hostednetwork | Out-Null
    exit 0
  }
  netsh wlan stop hostednetwork 2>&1 | Out-Null
  netsh wlan set hostednetwork mode=allow ssid=""$Ssid"" key=""$Key"" 2>&1 | Out-Null
  if ($LASTEXITCODE -ne 0) { exit 11 }
  netsh wlan start hostednetwork 2>&1 | Out-Null
  if ($LASTEXITCODE -ne 0) { exit 11 }
  Start-Service SharedAccess -ErrorAction SilentlyContinue
  $s = New-Object -ComObject HNetCfg.HNetShare
  # Share a real adapter, never a VPN adapter (a VPN becomes the default route when it connects).
  $routes = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Sort-Object RouteMetric
  $route = $routes | Where-Object { Get-NetAdapter -InterfaceIndex $_.ifIndex -Physical -ErrorAction SilentlyContinue } | Select-Object -First 1
  if (-not $route) { $route = $routes | Select-Object -First 1 }
  if (-not $route) { exit 10 }
  $pubName = (Get-NetAdapter -InterfaceIndex $route.ifIndex).Name
  $hosted = $null; $public = $null
  for ($i = 0; $i -lt 15 -and -not $hosted; $i++) {
    foreach ($c in $s.EnumEveryConnection) {
      $p = $s.NetConnectionProps.Invoke($c)
      if ($p.DeviceName -like '*Hosted Network*') { $hosted = $c }
      elseif ($p.Name -eq $pubName) { $public = $c }
    }
    if (-not $hosted) { Start-Sleep -Seconds 1 }
  }
  if (-not $hosted) { exit 13 }
  if (-not $public) { exit 10 }
  foreach ($c in $s.EnumEveryConnection) {
    $cfg = $s.INetSharingConfigurationForINetConnection.Invoke($c)
    if ($cfg.SharingEnabled) { $cfg.DisableSharing() }
  }
  $s.INetSharingConfigurationForINetConnection.Invoke($public).EnableSharing(0)
  $s.INetSharingConfigurationForINetConnection.Invoke($hosted).EnableSharing(1)
  exit 0
} catch { exit 12 }
";

    /// <summary>
    /// Stops the hotspot if QuickMirror started it. Returns false if it was left on.
    /// On app exit the legacy hotspot is left running, to avoid an admin prompt while closing.
    /// </summary>
    public async Task<bool> StopAsync(bool onExit = false)
    {
        if (!StartedByUs) return false;
        if (_legacy)
        {
            if (onExit) return false;
            var err = await RunLegacyAsync("stop", new HotspotInfo("x", "xxxxxxxx"));
            if (err != null) return false;
            _legacy = false;
            StartedByUs = false;
            return true;
        }
        try
        {
            var m = Manager();
            if (m != null && m.TetheringOperationalState == TetheringOperationalState.On)
                await m.StopTetheringAsync();
        }
        catch { }
        StartedByUs = false;
        return true;
    }

    /// <summary>Text for a "join this Wi-Fi" QR code (phone camera / Wi-Fi settings understand it).</summary>
    public static string WifiQrPayload(HotspotInfo i)
    {
        static string Esc(string s) => s
            .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,")
            .Replace(":", "\\:").Replace("\"", "\\\"");
        return $"WIFI:T:WPA;S:{Esc(i.Ssid)};P:{Esc(i.Password)};;";
    }
}
