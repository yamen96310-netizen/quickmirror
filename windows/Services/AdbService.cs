using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QuickMirror.Services;

public class AdbService
{
    public static readonly string ToolsDir = Path.Combine(AppContext.BaseDirectory, "tools", "scrcpy");
    public string AdbPath => Path.Combine(ToolsDir, "adb.exe");
    public string ScrcpyPath => Path.Combine(ToolsDir, "scrcpy.exe");
    public bool ToolsPresent => File.Exists(AdbPath) && File.Exists(ScrcpyPath);

    public async Task<string> RunAsync(string args, int timeoutMs = 15000)
    {
        var psi = new ProcessStartInfo(AdbPath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } }
        return await outTask + await errTask;
    }

    public Task StartServerAsync() => RunAsync("start-server", 20000);

    public async Task<List<Device>> ListDevicesAsync()
    {
        var text = await RunAsync("devices -l");
        var list = new List<Device>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || line.StartsWith('*')) continue;
            var model = parts.FirstOrDefault(x => x.StartsWith("model:"))?[6..].Replace('_', ' ') ?? "Android";
            list.Add(new Device(parts[0], parts[1], model));
        }
        return list;
    }

    /// <summary>USB device -> Wi-Fi: tcpip 5555, read IP, connect. Returns endpoint or null.</summary>
    public async Task<string?> SwitchToWifiAsync(string serial)
    {
        var route = await RunAsync($"-s {serial} shell ip route");
        var m = Regex.Match(route, @"wlan0.*?src (\d+\.\d+\.\d+\.\d+)");
        if (!m.Success) return null;
        var endpoint = $"{m.Groups[1].Value}:5555";
        await RunAsync($"-s {serial} tcpip 5555");
        await Task.Delay(1500);
        var res = await RunAsync($"connect {endpoint}");
        if (!res.Contains("connected")) return null;
        SavedDevices.Add(endpoint);
        return endpoint;
    }

    public async Task<bool> ConnectAsync(string endpoint)
        => (await RunAsync($"connect {endpoint}", 6000)).Contains("connected");

    /// <summary>Waits for the phone to show up after scanning the QR code, then pairs and connects.</summary>
    public async Task<string?> PairByQrAsync(string name, string password, CancellationToken ct)
    {
        string? pairEndpoint = null;
        string? ip = null;

        while (!ct.IsCancellationRequested && pairEndpoint == null)
        {
            var svc = await RunAsync("mdns services", 8000);
            foreach (var line in svc.Split('\n'))
            {
                var p = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3 && p[0] == name && p[1].Contains("_adb-tls-pairing"))
                {
                    pairEndpoint = p[2].Trim();
                    ip = pairEndpoint.Split(':')[0];
                }
            }
            if (pairEndpoint == null) await Task.Delay(1500, ct).ContinueWith(_ => { });
        }
        if (pairEndpoint == null) return null;

        var result = await RunAsync($"pair {pairEndpoint} {password}", 20000);
        if (!result.Contains("Successfully paired")) return null;

        for (int i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            var svc = await RunAsync("mdns services", 8000);
            foreach (var line in svc.Split('\n'))
            {
                var p = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 3 && p[1].Contains("_adb-tls-connect") && p[2].StartsWith(ip + ":"))
                {
                    var endpoint = p[2].Trim();
                    if (await ConnectAsync(endpoint)) { SavedDevices.Add(endpoint); return endpoint; }
                }
            }
            await Task.Delay(1500);
        }
        return null;
    }
}

/// <summary>Remembers Wi-Fi endpoints in %AppData%\QuickMirror\devices.json.</summary>
public static class SavedDevices
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickMirror", "devices.json");

    public static List<string> Load()
    {
        try { return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public static void Add(string endpoint)
    {
        var list = Load();
        if (list.Contains(endpoint)) return;
        list.Add(endpoint);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list));
    }
}
