using System.Collections.ObjectModel;
using System.IO;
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
        var list = await _adb.ListDevicesAsync();
        var snap = string.Join("|", list.Select(d => d.Serial + d.State));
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

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshBtn.IsEnabled = false;
        Status("Restoring devices...");
        await _adb.RestoreAsync();
        await UpdateListAsync(true);
        Status(_devices.Count == 0
            ? "No phone found. Turn on Wireless debugging on the phone (same Wi-Fi), or plug in USB."
            : $"Found {_devices.Count} device(s).");
        RefreshBtn.IsEnabled = true;
    }

    private Device? Selected(bool needReady = false)
    {
        if (DeviceList.SelectedItem is not Device d) { Status("Select a phone first."); return null; }
        if (needReady && !d.IsReady) { Status("Phone not ready: " + d.State); return null; }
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
        Status(ep == null ? "Pairing failed or timed out." : $"Paired and connected ({ep}). Next time just click Refresh.");
    }

    private void Status(string s) => StatusText.Text = s;
}
