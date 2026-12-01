using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;
using QuickMirror.Services;

namespace QuickMirror;

/// <summary>Share this PC's Wi-Fi so the phone can join it (no cable, no router needed).</summary>
public class HotspotWindow : Window
{
    private readonly AdbService _adb;
    private readonly HotspotService _hotspot;
    private readonly CancellationToken _appToken;
    private readonly Button _toggle;
    private readonly TextBlock _status;
    private readonly TextBlock _creds;
    private readonly Border _qrBox;
    private readonly Image _qr;
    private CancellationTokenSource? _wait;
    private bool _on;

    public HotspotWindow(AdbService adb, HotspotService hotspot, Window owner, CancellationToken appToken)
    {
        _adb = adb; _hotspot = hotspot; _appToken = appToken;

        Title = "PC hotspot";
        Width = 400; SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("Bg");
        Foreground = (Brush)Application.Current.FindResource("Fg");

        _toggle = new Button
        {
            Content = "Start PC hotspot",
            Style = (Style)Application.Current.FindResource("AccentButton"),
            Margin = new Thickness(0, 12, 0, 0)
        };
        _toggle.Click += Toggle_Click;

        _qr = new Image { Width = 260, Height = 260 };
        _qrBox = new Border
        {
            Background = Brushes.White, Padding = new Thickness(8), Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed, Child = _qr
        };
        _creds = new TextBlock { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        _status = new TextBlock
        {
            Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.FindResource("Muted"),
            Text = "First time with this phone? Close this window, click Pair by QR, then Trust phone."
        };

        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "Share this PC's Wi-Fi and join it with the phone. Wireless debugging then works " +
                           "without a cable, and the phone app turns it back on each time it joins."
                },
                _toggle, _qrBox, _creds, _status
            }
        };

        Closed += (_, _) => _wait?.Cancel();
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        _toggle.IsEnabled = false;
        try { if (_on) await StopAsync(); else await StartAsync(); }
        finally { _toggle.IsEnabled = true; }
    }

    private async Task StartAsync()
    {
        _status.Text = "Starting hotspot...";
        var (info, error) = await _hotspot.StartAsync(HotspotService.LoadSettings(), msg => _status.Text = msg);
        if (info == null) { _status.Text = error ?? "Could not start the hotspot."; return; }

        _qr.Source = MakeQr(HotspotService.WifiQrPayload(info));
        _qrBox.Visibility = Visibility.Visible;
        _creds.Text = $"Network: {info.Ssid}\nPassword: {info.Password}";
        _creds.Visibility = Visibility.Visible;
        _toggle.Content = "Stop hotspot";
        _on = true;
        _status.Text = "Hotspot is on. On the phone, scan this QR with the camera (or Settings > Wi-Fi). Waiting for the phone...";

        _wait?.Cancel();
        _wait = CancellationTokenSource.CreateLinkedTokenSource(_appToken);
        _ = WaitForPhoneAsync(_wait.Token);
    }

    private async Task StopAsync()
    {
        _wait?.Cancel();
        _status.Text = "Stopping hotspot...";
        var stopped = await _hotspot.StopAsync();
        _qrBox.Visibility = Visibility.Collapsed;
        _creds.Visibility = Visibility.Collapsed;
        _toggle.Content = "Start PC hotspot";
        _on = false;
        _status.Text = stopped
            ? "Hotspot stopped."
            : "The hotspot was left on (it was started outside QuickMirror, or stopping was not approved). Turn it off in Windows settings.";
    }

    /// <summary>Keeps looking for the phone (mDNS first, then a port scan) for up to 5 minutes.</summary>
    private async Task WaitForPhoneAsync(CancellationToken ct)
    {
        for (int i = 0; i < 40 && !ct.IsCancellationRequested; i++)
        {
            try { await Task.Delay(4000, ct); } catch { return; }
            try
            {
                if (await PhoneConnectedAsync() ) { Done(); return; }
                await _adb.RestoreAsync();
                if (await PhoneConnectedAsync()) { Done(); return; }
                _status.Text = "Searching for the phone on the hotspot...";
                await _adb.FindPhoneOnHotspotAsync(ct);
                if (await PhoneConnectedAsync()) { Done(); return; }
            }
            catch (OperationCanceledException) { return; }
            catch { }
        }
        if (!ct.IsCancellationRequested)
            _status.Text = "No phone found yet. Make sure it joined the hotspot, Wireless debugging is on, and you tapped Allow on the phone. Then click Refresh in the main window.";
    }

    private void Done() => _status.Text =
        "Phone connected over the hotspot. Close this window, select it, and click Trust phone if you haven't yet.";

    private async Task<bool> PhoneConnectedAsync()
        => (await _adb.ListDevicesAsync()).Any(d => d.IsReady && (d.Serial.Contains(':') || d.Serial.Contains("_adb-tls")));

    private static BitmapImage MakeQr(string payload)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data).GetGraphic(10);
        var bmp = new BitmapImage();
        using var ms = new MemoryStream(png);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
