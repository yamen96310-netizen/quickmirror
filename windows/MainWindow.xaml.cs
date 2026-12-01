using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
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

    public MainWindow()
    {
        InitializeComponent();
        _scrcpy = new ScrcpyService(_adb);
        DeviceList.ItemsSource = _devices;
        Loaded += async (_, _) => await StartupAsync();
        Closed += (_, _) => { _cts.Cancel(); _scrcpy.StopAll(); };
    }

    private async Task StartupAsync()
    {
        if (!_adb.ToolsPresent)
        {
            Status("adb/scrcpy not found. Run: pwsh third_party/get-tools.ps1 windows/tools");
            return;
        }
        Status("Starting adb...");
        await _adb.StartServerAsync();
        Status("Plug in your phone, or click Pair by QR.");

        // Reconnect saved Wi-Fi devices in the background
        foreach (var ep in SavedDevices.Load())
            _ = _adb.ConnectAsync(ep);

        await PollLoopAsync();
    }

    // Polls `adb devices -l` every 2 s (simple and reliable).
    private async Task PollLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var list = await _adb.ListDevicesAsync();
                var snap = string.Join("|", list.Select(d => d.Serial + d.State));
                if (snap != _lastSnapshot)
                {
                    _lastSnapshot = snap;
                    var selected = (DeviceList.SelectedItem as Device)?.Serial;
                    _devices.Clear();
                    foreach (var d in list) _devices.Add(d);
                    DeviceList.SelectedItem = _devices.FirstOrDefault(d => d.Serial == selected)
                                              ?? _devices.FirstOrDefault(d => d.IsReady);
                    if (list.Any(d => d.State == "unauthorized"))
                        Status("Look at your phone and tap Allow on the USB debugging prompt.");
                }
                await Task.Delay(2000, _cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Status("Error: " + ex.Message); await Task.Delay(3000); }
        }
    }

    private Device? Selected()
    {
        if (DeviceList.SelectedItem is Device d) return d;
        Status("Select a phone first.");
        return null;
    }

    private void Mirror_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } d) return;
        if (!d.IsReady) { Status("Phone not ready: " + d.State); return; }
        _scrcpy.Start(d, new MirrorOptions(
            StayAwake.IsChecked == true, ScreenOff.IsChecked == true, LowQuality.IsChecked == true));
        Status($"Mirroring {d.Model}...");
    }

    private async void Wifi_Click(object sender, RoutedEventArgs e)
    {
        if (Selected() is not { } d) return;
        if (d.IsWifi) { Status("Already on Wi-Fi."); return; }
        if (!d.IsReady) { Status("Phone not ready: " + d.State); return; }
        Status("Switching to Wi-Fi...");
        var ep = await _adb.SwitchToWifiAsync(d.Serial);
        Status(ep == null
            ? "Could not switch. Is the phone on the same Wi-Fi as this PC?"
            : $"Connected over Wi-Fi ({ep}). You can unplug the cable.");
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
            Title = "Pair by QR", Width = 380, Height = 460, Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Children =
                {
                    new TextBlock { Text = "On the phone: Developer options > Wireless debugging > Pair device with QR code, then scan:", TextWrapping = TextWrapping.Wrap },
                    new Image { Source = bmp, Width = 300, Height = 300, Margin = new Thickness(0, 12, 0, 0) }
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
        Status(ep == null ? "Pairing failed or timed out." : $"Paired and connected ({ep}).");
    }

    private void Status(string s) => StatusText.Text = s;
}
