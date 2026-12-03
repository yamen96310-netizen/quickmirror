using System.Collections.ObjectModel;
using System.IO;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using QuickMirror.Services;

namespace QuickMirror;

public partial class MainWindow : Window
{
    private readonly AdbService _adb = new();
    private readonly ScrcpyService _scrcpy;
    private readonly ObservableCollection<Device> _devices = new();
    private readonly CancellationTokenSource _cts = new();
    private string _lastSnapshot = "";
    private readonly Dictionary<string, string> _ids = new();
    private readonly HashSet<string> _armed = new();   // phones already checked for TCP/IP (hotspot) mode this session
    private int _netGen;
    private readonly HotspotService _hotspot = new();
    private HotspotWindow? _hotspotWin;

    public MainWindow()
    {
        InitializeComponent();
        _scrcpy = new ScrcpyService(_adb);
        DeviceList.ItemsSource = _devices;
        Loaded += async (_, _) => await StartupAsync();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        Closed += (_, _) =>
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            _cts.Cancel(); _scrcpy.StopAll();
            try { Task.Run(() => _hotspot.StopAsync(onExit: true)).Wait(4000); } catch { }
        };
    }

    private async Task StartupAsync()
    {
        if (!_adb.ToolsPresent)
        {
            Status("adb/scrcpy not found. Run: powershell -File third_party\\get-tools.ps1 windows\\tools");
            return;
        }
        Status("Starting adb...");
        await _adb.StartServerAsync();
        Status("Restoring known phones...");
        _ = _adb.RestoreAsync();
        await PollLoopAsync();
    }

    private async Task PollLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await UpdateListAsync(false);
                await Task.Delay(2000, _cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Status("Error: " + ex.Message); await Task.Delay(3000); }
        }
    }

    private async Task UpdateListAsync(bool force)
    {
        var list = await WithTrustAsync(await _adb.ListDevicesAsync());
        var snap = string.Join("|", list.Select(d => d.Serial + d.State + d.Trusted));
        if (!force && snap == _lastSnapshot) return;
        _lastSnapshot = snap;

        var selected = (DeviceList.SelectedItem as Device)?.Serial;
        _devices.Clear();
        foreach (var d in list) _devices.Add(d);
        DeviceList.SelectedItem = _devices.FirstOrDefault(d => d.Serial == selected)
                                  ?? _devices.FirstOrDefault(d => d.IsReady);
        if (list.Any(d => d.State == "unauthorized"))
            Status("Look at your phone and tap Allow on the USB debugging prompt.");
    }

    /// <summary>Marks each ready phone as trusted only if its ID is in the trusted list.</summary>
    private async Task<List<Device>> WithTrustAsync(List<Device> list)
    {
        foreach (var k in _ids.Keys.Where(k => !list.Any(d => d.Serial == k && d.IsReady)).ToList())
            _ids.Remove(k); // serial gone: never reuse its ID for a different phone
        _armed.RemoveWhere(k => !list.Any(d => d.Serial == k && d.IsReady));

        var trusted = TrustedDevices.Load();
        var result = new List<Device>();
        foreach (var d in list)
        {
            string? id = null;
            if (d.IsReady && !_ids.TryGetValue(d.Serial, out id))
            {
                id = await _adb.GetDeviceIdAsync(d.Serial);
                if (id != null) _ids[d.Serial] = id;
            }
            var trustedNow = id != null && trusted.Contains(id);
            result.Add(d with { DeviceId = id, Trusted = trustedNow });
            // Trusted phone seen: make sure it is in TCP/IP mode, so its own hotspot works later without a cable.
            if (trustedNow && _armed.Add(d.Serial)) _ = ArmAsync(d.Serial);
            // Remember a trusted phone's Wi-Fi address, so it can be found again by a port scan when mDNS fails (e.g. PC VPN).
            if (trustedNow && System.Text.RegularExpressions.Regex.IsMatch(d.Serial, @"^\d+\.\d+\.\d+\.\d+:\d+$")
                && !SavedDevices.Load().Contains(d.Serial))
                SavedDevices.Replace(d.Serial);
        }
        return result;
    }

    private async Task ArmAsync(string serial)
    {
        try
        {
            if (await _adb.ArmTcpAsync(serial))
                Status("Phone is ready for its own hotspot: turn the hotspot on, join this PC to it, and it connects by itself.");
            await UpdateListAsync(true);
        }
        catch { }
    }

    // PC network changed: the phone needs a few seconds to re-enable Wireless debugging, so retry.
    private async void OnNetworkChanged(object? sender, EventArgs e)
    {
        var gen = Interlocked.Increment(ref _netGen);
        for (int i = 0; i < 3; i++)
        {
            try { await Task.Delay(i == 0 ? 2000 : 5000, _cts.Token); } catch { return; }
            if (gen != _netGen) return;
            try { await _adb.RestoreAsync(); } catch { }
            try
            {
                if (!(await _adb.ListDevicesAsync()).Any(d => d.IsReady))
                    await _adb.FindPhoneAsync(_cts.Token);
            }
            catch { }
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshBtn.IsEnabled = false;
        Status("Restoring devices...");
        await _adb.RestoreAsync();
        await UpdateListAsync(true);
        if (_devices.Count == 0)
        {
            Status("Searching for the phone on the network...");
            try { await _adb.FindPhoneAsync(_cts.Token); } catch { }
            await UpdateListAsync(true);
        }
        Status(_devices.Count == 0
            ? "No phone found. " + _adb.LastScanReport + " Make sure Wireless debugging is ON on the phone (same Wi-Fi), or use Connect by IP, or plug in USB."
            : $"Found {_devices.Count} device(s).");
        RefreshBtn.IsEnabled = true;
    }

    private Device? Selected(bool needReady = false)
    {
        if (DeviceList.SelectedItem is not Device d) { Status("Select a phone first."); return null; }
        if (needReady && !d.IsReady) { Status("Phone not ready: " + d.State); return null; }
        if (needReady && !d.Trusted)
        {
            Status("This phone is not trusted. Click \"Trust phone\" and enter the PIN set in the phone app.");
            return null;
        }
        return d;
    }

    private void Mirror_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(true) is not { } d) return;
        _scrcpy.Start(d, new MirrorOptions(
            StayAwake.IsChecked == true, ScreenOff.IsChecked == true, LowQuality.IsChecked == true));
        Status($"Mirroring {d.Model}...");
    }

    private void Files_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(true) is not { } d) return;
        new FilesWindow(_adb, d) { Owner = this }.Show();
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (Selected(true) is not { } d) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        Status($"Sending {files.Length} item(s) to Download...");
        var r = await _adb.PushAsync(d.Serial, files, "/sdcard/Download");
        Status("Sent to the phone's Download folder. " + r);
    }

    private async void Trust_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } d) return;
        if (!d.IsReady) { Status("Phone not ready: " + d.State); return; }
        if (d.DeviceId == null) { Status("Could not read the phone's ID. Try again."); return; }

        if (!d.Trusted)
        {
            if (AskPin() is not { } pin) return;
            Status("Checking PIN...");
            switch (await _adb.VerifyPinAsync(d.Serial, pin))
            {
                case PinResult.Ok: break;
                case PinResult.Bad: Status("Wrong PIN."); return;
                case PinResult.Locked: Status("Too many wrong tries. The phone locked PIN checks for 5 minutes."); return;
                case PinResult.NotSet: Status("No PIN set yet. Open the QuickMirror phone app and tap Set / change PIN."); return;
                default: Status("QuickMirror phone app not found. Install the APK and open it once."); return;
            }
            TrustedDevices.Add(d.DeviceId);
        }

        // Lets the phone app turn Wireless debugging back on after a Wi-Fi change.
        var g = await _adb.GrantSecureSettingsAsync(d.Serial);
        Status(g.Length == 0
            ? "Trusted. The phone will now re-enable Wireless debugging by itself when Wi-Fi changes."
            : g.Contains("SecurityException")
                ? "Trusted, but the phone refused the permission. On Xiaomi: Developer options > turn on \"USB debugging (Security settings)\", then click Trust phone again."
                : "Trusted, but the permission failed: " + g);
        await UpdateListAsync(true);
    }

    private async void ConnectIp_Click(object sender, RoutedEventArgs e)
    {
        var text = AskText("Connect by IP", "Phone IP (shown in the QuickMirror phone app), or IP:port from Wireless debugging:")?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        if (!System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d{1,3}(\.\d{1,3}){3}(:\d{1,5})?$"))
        {
            Status("Enter an address like 192.168.1.20 or 192.168.1.20:41234.");
            return;
        }
        Status("Connecting...");
        string? endpoint = null;
        try
        {
            if (text.Contains(':'))
            {
                if (await _adb.ConnectAsync(text)) { endpoint = text; SavedDevices.Replace(text); }
            }
            else endpoint = await _adb.FindPhoneAtAsync(text, _cts.Token);
        }
        catch (Exception ex) { Status("Failed: " + ex.Message); return; }
        await UpdateListAsync(true);
        Status(endpoint != null
            ? $"Connected to {endpoint}. Select it and click Trust phone."
            : "Could not connect. Check the address, that Wireless debugging is ON, and that this PC was paired with the phone (Pair by QR).");
    }

    private string? AskText(string title, string prompt)
    {
        var box = new TextBox { FontSize = 16, Margin = new Thickness(0, 10, 0, 12), Padding = new Thickness(6) };
        var ok = new Button { Content = "OK", IsDefault = true, Style = (Style)FindResource("AccentButton") };
        var win = new Window
        {
            Title = title, Width = 360, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"),
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap }, box, ok }
            }
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => box.Focus();
        return win.ShowDialog() == true ? box.Text : null;
    }

    private string? AskPin()
    {
        var box = new PasswordBox { MaxLength = 8, FontSize = 18, Margin = new Thickness(0, 10, 0, 12) };
        var ok = new Button { Content = "OK", IsDefault = true, Style = (Style)FindResource("AccentButton") };
        var win = new Window
        {
            Title = "Phone PIN", Width = 320, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"),
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = "Enter the PIN set in the QuickMirror phone app:", TextWrapping = TextWrapping.Wrap },
                    box, ok
                }
            }
        };
        ok.Click += (_, _) => win.DialogResult = true;
        win.Loaded += (_, _) => box.Focus();
        return win.ShowDialog() == true && box.Password.Length > 0 ? box.Password : null;
    }

    private async void Wifi_Click(object sender, RoutedEventArgs e)
    {
        if (Selected(true) is not { } d) return;
        if (d.IsWifi) { Status("Already on Wi-Fi."); return; }
        Status("Switching to Wi-Fi...");
        var ep = await _adb.SwitchToWifiAsync(d.Serial);
        Status(ep == null
            ? "Could not switch. Is the phone on the same Wi-Fi as this PC?"
            : $"Connected over Wi-Fi ({ep}). You can unplug the cable.");
    }

    private void Hotspot_Click(object sender, RoutedEventArgs e)
    {
        if (_hotspotWin is { IsLoaded: true }) { _hotspotWin.Activate(); return; }
        _hotspotWin = new HotspotWindow(_adb, _hotspot, this, _cts.Token);
        _hotspotWin.Show();
    }

    private async void Qr_Click(object sender, RoutedEventArgs e)
    {
        var name = "QM" + RandomNumberGenerator.GetInt32(1000, 9999);
        var password = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 8);
        var payload = $"WIFI:T:ADB;S:{name};P:{password};;";

        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data).GetGraphic(10);
        var bmp = new BitmapImage();
        using (var ms = new MemoryStream(png))
        {
            bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms; bmp.EndInit();
        }

        var win = new Window
        {
            Title = "Pair by QR", Width = 380, Height = 470, Owner = this,
            Background = (Brush)FindResource("Bg"), Foreground = (Brush)FindResource("Fg"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = "On the phone: Developer options > Wireless debugging > Pair device with QR code, then scan:", TextWrapping = TextWrapping.Wrap },
                    new Border { Background = Brushes.White, Padding = new Thickness(8), Margin = new Thickness(0, 12, 0, 0),
                                 Child = new Image { Source = bmp, Width = 280, Height = 280 } }
                }
            }
        };

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        win.Closed += (_, _) => cts.Cancel();
        win.Show();
        Status("Waiting for QR scan...");

        var ep = await _adb.PairByQrAsync(name, password, cts.Token);
        if (win.IsLoaded) win.Close();
        Status(ep == null ? "Pairing failed or timed out." : $"Paired and connected ({ep}). Now select it and click Trust phone.");
    }

    private void Status(string s) => StatusText.Text = s;
}
