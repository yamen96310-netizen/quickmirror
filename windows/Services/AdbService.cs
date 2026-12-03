using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QuickMirror.Services;

public record RemoteItem(string Name, bool IsDir)
{
    public string Display => (IsDir ? "📁  " : "📄  ") + Name;
}

public enum PinResult { Ok, Bad, Locked, NotSet, NoHelper }

public class AdbService
{
    public static readonly string ToolsDir = Path.Combine(AppContext.BaseDirectory, "tools", "scrcpy");
    public string AdbPath => Path.Combine(ToolsDir, "adb.exe");
    public string ScrcpyPath => Path.Combine(ToolsDir, "scrcpy.exe");
    public bool ToolsPresent => File.Exists(AdbPath) && File.Exists(ScrcpyPath);

    // ---------- process helpers ----------
    public Task<string> RunAsync(string args, int timeoutMs = 15000)
        => RunCoreAsync(psi => psi.Arguments = args, timeoutMs);

    public Task<string> RunArgsAsync(IEnumerable<string> args, int timeoutMs = 15000)
        => RunCoreAsync(psi => { foreach (var a in args) psi.ArgumentList.Add(a); }, timeoutMs);

    private async Task<string> RunCoreAsync(Action<ProcessStartInfo> configure, int timeoutMs)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        configure(psi);
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } }
        return await outTask + await errTask;
    }

    private static string LastLine(string text)
        => text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).LastOrDefault() ?? "";

    public Task StartServerAsync() => RunAsync("start-server", 20000);

    // ---------- devices ----------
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

    /// <summary>
    /// Restores known phones without scanning again: pairing is remembered by the phone,
    /// only the Wireless-debugging port changes, so we look it up via mDNS.
    /// </summary>
    public async Task RestoreAsync()
    {
        await ConnectGatewayAsync();   // PC joined the phone's own hotspot: the phone is the gateway
        await RunAsync("reconnect offline", 8000);

        var endpoints = new HashSet<string>(SavedDevices.Load());
        var svc = await RunAsync("mdns services", 8000);
        foreach (var line in svc.Split('\n'))
        {
            var p = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 3 && p[1].Contains("_adb-tls-connect")) endpoints.Add(p[2].Trim());
        }
        await Task.WhenAll(endpoints.Select(ConnectAsync));
    }

    public async Task<string?> SwitchToWifiAsync(string serial)
    {
        var route = await RunAsync($"-s {serial} shell ip route");
        var m = Regex.Match(route, @"wlan0.*?src (\d+\.\d+\.\d+\.\d+)");
        if (!m.Success)
        {
            // No Wi-Fi client address: the phone may be hosting a hotspot that this PC joined.
            // Switch to TCP/IP mode over the cable, then connect to the PC's gateway (= the phone).
            if (GatewayCandidates().Count == 0) return null;
            await RunAsync($"-s {serial} tcpip 5555");
            var myId = await GetDeviceIdAsync(serial);
            for (int i = 0; i < 6; i++)
            {
                await Task.Delay(1000);
                var ep = await ConnectGatewayAsync();
                if (ep != null && myId != null && await GetDeviceIdAsync(ep) == myId) return ep;
            }
            return null;
        }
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

    // ---------- phone's own hotspot (TCP/IP mode on port 5555) ----------
    // While a phone hosts a hotspot, Android will not enable Wireless debugging, but adb's classic TCP/IP mode
    // ("adb tcpip 5555") still listens on every interface, including the hotspot. When this PC joins the hotspot,
    // the phone is the PC's default gateway, so no scan, pairing or mDNS is needed.

    /// <summary>Default-gateway addresses of this PC's real networks (not VPN/virtual adapters).</summary>
    public static List<string> GatewayCandidates()
    {
        var list = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
            if (Regex.IsMatch(nic.Description, "VPN|TAP|Wintun|WireGuard|vEthernet|VMware|VirtualBox|Bluetooth", RegexOptions.IgnoreCase)) continue;
            foreach (var g in nic.GetIPProperties().GatewayAddresses)
            {
                var a = g.Address.ToString();
                if (g.Address.AddressFamily == AddressFamily.InterNetwork && a != "0.0.0.0") list.Add(a);
            }
        }
        return list.Distinct().ToList();
    }

    private static async Task<bool> PortOpenAsync(string ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(timeoutMs);
            await client.ConnectAsync(ip, port, timeout.Token);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Waits until the endpoint shows as "device" or "unauthorized"; returns its last state (null = not listed).</summary>
    private async Task<string?> WaitStateAsync(string endpoint, int timeoutMs)
    {
        string? state = null;
        var end = Environment.TickCount64 + timeoutMs;
        do
        {
            state = (await ListDevicesAsync()).FirstOrDefault(d => d.Serial == endpoint)?.State;
            if (state is "device" or "unauthorized") return state;
            await Task.Delay(300);
        } while (Environment.TickCount64 < end);
        return state;
    }

    /// <summary>
    /// Tries the PC's default gateway on port 5555 (fast: a closed port is skipped in under a second).
    /// Returns the endpoint of a phone that answered, or null.
    /// </summary>
    public async Task<string?> ConnectGatewayAsync(CancellationToken ct = default)
    {
        foreach (var gw in GatewayCandidates())
        {
            if (!await PortOpenAsync(gw, 5555, 800, ct)) continue;
            var ep = gw + ":5555";
            if (!await ConnectAsync(ep)) continue;
            var state = await WaitStateAsync(ep, 3000);
            if (state == "device") { SavedDevices.Replace(ep); return ep; }
            if (state == "unauthorized") return ep;   // the phone shows "Allow USB debugging?": the window tells the user
            await RunAsync($"disconnect {ep}", 3000);
        }
        return null;
    }

    /// <summary>
    /// Puts a trusted phone into TCP/IP mode (port 5555) so it can be reached through its own hotspot later.
    /// Works over USB or over Wi-Fi (no cable needed once the phone is paired). It resets when the phone reboots,
    /// so this is repeated the next time the phone is seen. Returns true if the phone was switched just now.
    /// </summary>
    public async Task<bool> ArmTcpAsync(string serial)
    {
        var port = LastLine(await RunArgsAsync(new[] { "-s", serial, "shell", "getprop", "service.adb.tcp.port" }, 6000));
        if (port == "5555") return false;
        var res = await RunArgsAsync(new[] { "-s", serial, "tcpip", "5555" }, 8000);
        if (!res.Contains("restarting in TCP mode")) return false;

        // Over Wi-Fi the connection drops while adbd restarts: reconnect on the new port.
        var m = Regex.Match(serial, @"^(\d+\.\d+\.\d+\.\d+):\d+$");
        if (m.Success)
        {
            var ep = m.Groups[1].Value + ":5555";
            for (int i = 0; i < 8; i++)
            {
                await Task.Delay(1000);
                if (await ConnectAsync(ep) && await WaitStateAsync(ep, 2000) == "device") { SavedDevices.Replace(ep); break; }
            }
        }
        return true;
    }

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

    // ---------- phone on this PC's hotspot (works even when mDNS discovery is blocked) ----------
    private const string HotspotGateway = "192.168.137.1";

    /// <summary>True while this PC is hosting the Windows hotspot (it owns 192.168.137.1).</summary>
    public static bool HotspotActive() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            n.OperationalStatus == OperationalStatus.Up &&
            n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == HotspotGateway));

    /// <summary>What the last search looked at (shown to the user when nothing was found).</summary>
    public string LastScanReport { get; private set; } = "";

    // A computer, router or printer usually has one of these open; a phone almost never does.
    private static readonly int[] BusyPorts = { 22, 53, 80, 135, 139, 443, 445, 554, 3389, 8080, 9100 };

    /// <summary>
    /// Finds the phone without mDNS: looks at phones connected before and at the other devices on this PC's
    /// networks (Wi-Fi, Ethernet, hotspot), scans them for the Wireless-debugging port (random, so scanned)
    /// and runs "adb connect". Returns the endpoint, or null if nothing was found.
    /// </summary>
    public async Task<string?> FindPhoneAsync(CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(75));
        var token = budget.Token;
        var report = new List<string>();
        try
        {
            var ips = new List<string>();
            foreach (var saved in SavedDevices.Load().TakeLast(4))
            {
                var ip = saved.Split(':')[0];
                if (!ips.Contains(ip)) ips.Add(ip);
            }
            foreach (var ip in await NeighborsAsync(token))
            {
                if (ips.Contains(ip) || await LooksLikeComputerAsync(ip, token)) continue;
                ips.Add(ip);
            }
            foreach (var ip in ips)
            {
                var endpoint = await FindPhoneAtAsync(ip, token, report);
                if (endpoint != null) { LastScanReport = ""; return endpoint; }
            }
            LastScanReport = ips.Count == 0
                ? "No other devices were seen on this PC's networks."
                : $"Looked at {ips.Count} device(s): " + string.Join("; ", report) + ".";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            LastScanReport = "The search timed out.";
        }
        return null;
    }

    /// <summary>Scans one IP for the Wireless-debugging port and connects. Returns the endpoint or null.</summary>
    public async Task<string?> FindPhoneAtAsync(string ip, CancellationToken ct, List<string>? report = null)
    {
        var ports = await OpenPortsAsync(ip, 5555, 5555, ct);
        ports.AddRange(await OpenPortsAsync(ip, 32768, 61000, ct));
        report?.Add($"{ip} ({ports.Count} open port(s))");
        foreach (var port in ports.Take(8))
        {
            var endpoint = $"{ip}:{port}";
            if (await ConnectAsync(endpoint)) { SavedDevices.Replace(endpoint); return endpoint; }
        }
        return null;
    }

    private static async Task<bool> LooksLikeComputerAsync(string ip, CancellationToken ct)
    {
        var tests = BusyPorts.Select(async port =>
        {
            try
            {
                using var client = new TcpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(400);
                await client.ConnectAsync(ip, port, timeout.Token);
                return true;
            }
            catch { return false; }
        });
        return (await Task.WhenAll(tests)).Any(x => x);
    }

    /// <summary>Other devices on every normal network this PC is on (not VPNs).</summary>
    private static async Task<List<string>> NeighborsAsync(CancellationToken ct)
    {
        var found = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp) continue;
            if (Regex.IsMatch(nic.Description, "VPN|TAP|Wintun|WireGuard|vEthernet|VMware|VirtualBox|Bluetooth", RegexOptions.IgnoreCase)) continue;
            foreach (var ua in nic.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var o = ua.Address.GetAddressBytes();
                if (o[0] == 169) continue; // no real address
                found.AddRange(await NeighborsOnAsync(ua.Address.ToString(), o, ct));
            }
        }
        return found.Distinct().ToList();
    }

    private static async Task<List<string>> NeighborsOnAsync(string localIp, byte[] o, CancellationToken ct)
    {
        var prefix = $"{o[0]}.{o[1]}.{o[2]}.";
        // Ping everything once so Windows learns who is there, then read the ARP table.
        using var gate = new SemaphoreSlim(64);
        await Task.WhenAll(Enumerable.Range(1, 254).Select(async i =>
        {
            await gate.WaitAsync(ct);
            try { using var ping = new Ping(); await ping.SendPingAsync(prefix + i, 300); }
            catch { }
            finally { gate.Release(); }
        }));

        var psi = new ProcessStartInfo("arp", $"-a -N {localIp}")
        { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync(ct);
        return Regex.Matches(text, @"(\d+\.\d+\.\d+\.\d+)\s+([0-9a-f]{2}-){5}[0-9a-f]{2}\s+dynamic", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value)
            .Where(ip => ip.StartsWith(prefix) && ip != localIp && !ip.EndsWith(".255"))
            .Distinct().ToList();
    }

    private static async Task<List<int>> OpenPortsAsync(string ip, int from, int to, CancellationToken ct)
    {
        var open = new System.Collections.Concurrent.ConcurrentBag<int>();
        using var gate = new SemaphoreSlim(600);
        await Task.WhenAll(Enumerable.Range(from, to - from + 1).Select(async port =>
        {
            await gate.WaitAsync(ct);
            try
            {
                using var client = new TcpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(300);
                await client.ConnectAsync(ip, port, timeout.Token);
                open.Add(port);
            }
            catch { }
            finally { gate.Release(); }
        }));
        return open.OrderBy(x => x).ToList();
    }

    // ---------- trust (PIN) and permissions ----------
    /// <summary>Stable per-phone ID (stays the same on USB and Wi-Fi).</summary>
    public async Task<string?> GetDeviceIdAsync(string serial)
    {
        var id = LastLine(await RunArgsAsync(
            new[] { "-s", serial, "shell", "settings", "get", "secure", "android_id" }, 8000));
        return id.Length >= 8 && !id.Contains(' ') ? id : null;
    }

    /// <summary>Asks the QuickMirror phone app to check the PIN (via its content provider).</summary>
    public async Task<PinResult> VerifyPinAsync(string serial, string pin)
    {
        if (pin.Length == 0 || !pin.All(char.IsDigit)) return PinResult.Bad;
        var o = await RunArgsAsync(new[] { "-s", serial, "shell", "content", "call",
            "--uri", "content://com.quickmirror.pin", "--method", "verify", "--arg", pin }, 10000);
        if (o.Contains("result=ok")) return PinResult.Ok;
        if (o.Contains("result=locked")) return PinResult.Locked;
        if (o.Contains("result=notset")) return PinResult.NotSet;
        if (o.Contains("result=bad")) return PinResult.Bad;
        return PinResult.NoHelper;
    }

    /// <summary>Lets the phone app turn Wireless debugging back on after a Wi-Fi change. Empty = success.</summary>
    public async Task<string> GrantSecureSettingsAsync(string serial)
    {
        var result = (await RunArgsAsync(new[] { "-s", serial, "shell", "pm", "grant",
            "com.quickmirror", "android.permission.WRITE_SECURE_SETTINGS" })).Trim();
        if (result.Length == 0)
            // start the phone-side guard that keeps Wireless debugging on
            await RunArgsAsync(new[] { "-s", serial, "shell", "am", "start-foreground-service",
                "-n", "com.quickmirror/.WifiGuardService" });
        return result;
    }

    // ---------- file transfer (same connection: USB or Wi-Fi) ----------
    public async Task<List<RemoteItem>> ListDirAsync(string serial, string path)
    {
        var cmd = "ls -1 -p '" + path.Replace("'", "'\\''") + "'";
        var text = await RunArgsAsync(new[] { "-s", serial, "shell", cmd });
        var items = new List<RemoteItem>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim('\r');
            if (line.Length == 0 || line.StartsWith("ls:") || line.StartsWith("error:")) continue;
            var dir = line.EndsWith('/');
            items.Add(new RemoteItem(dir ? line[..^1] : line, dir));
        }
        return items.OrderByDescending(i => i.IsDir)
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<string> PushAsync(string serial, IEnumerable<string> localPaths, string remoteDir)
    {
        var last = "";
        foreach (var p in localPaths)
        {
            var res = await RunArgsAsync(
                new[] { "-s", serial, "push", p, remoteDir.TrimEnd('/') + "/" }, 3_600_000);
            last = LastLine(res);
        }
        return last;
    }

    public async Task<string> PullAsync(string serial, string remotePath, string localDir)
        => LastLine(await RunArgsAsync(new[] { "-s", serial, "pull", remotePath, localDir }, 3_600_000));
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

    /// <summary>Adds the endpoint and drops older entries for the same IP (the port changes every time).</summary>
    public static void Replace(string endpoint)
    {
        var host = endpoint.Split(':')[0];
        var list = Load().Where(e => e.Split(':')[0] != host).ToList();
        list.Add(endpoint);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list));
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
