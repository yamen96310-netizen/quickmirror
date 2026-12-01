using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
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

    /// <summary>Starts the hotspot. If one is already on, returns its current name and password instead.</summary>
    public async Task<(HotspotInfo? Info, string? Error)> StartAsync(HotspotInfo wanted)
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
            return (null, "Could not start the hotspot: " + ex.Message);
        }
    }

    /// <summary>Stops the hotspot if QuickMirror started it. Returns false if it was left on.</summary>
    public async Task<bool> StopAsync()
    {
        if (!StartedByUs) return false;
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
