using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using QuickMirror.Services;

namespace QuickMirror;

public partial class FilesWindow : Window
{
    private readonly AdbService _adb;
    private readonly Device _dev;
    private string _path = "/sdcard";
    private readonly ObservableCollection<RemoteItem> _items = new();

    public FilesWindow(AdbService adb, Device dev)
    {
        InitializeComponent();
        _adb = adb;
        _dev = dev;
        Title = $"Files - {dev.Model}";
        FileList.ItemsSource = _items;
        Loaded += async (_, _) => await LoadAsync();
    }

    private void Status(string s) => StatusText.Text = s;

    private async Task LoadAsync()
    {
        PathText.Text = _path;
        Status("Loading...");
        var list = await _adb.ListDirAsync(_dev.Serial, _path);
        _items.Clear();
        foreach (var i in list) _items.Add(i);
        Status(list.Count == 0 ? "Empty folder (or no permission)." : $"{list.Count} items");
    }

    private async void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_path == "/") return;
        var i = _path.TrimEnd('/').LastIndexOf('/');
        _path = i <= 0 ? "/" : _path[..i];
        await LoadAsync();
    }

    private async void FileList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is RemoteItem { IsDir: true } it)
        {
            _path = _path.TrimEnd('/') + "/" + it.Name;
            await LoadAsync();
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true };
        if (dlg.ShowDialog(this) == true) await SendAsync(dlg.FileNames);
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            await SendAsync((string[])e.Data.GetData(DataFormats.FileDrop)!);
    }

    private async Task SendAsync(string[] files)
    {
        Status($"Sending {files.Length} item(s)...");
        var r = await _adb.PushAsync(_dev.Serial, files, _path);
        Status("Done. " + r);
        await LoadAsync();
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        var sel = FileList.SelectedItems.Cast<RemoteItem>().ToList();
        if (sel.Count == 0) { Status("Select files or folders first."); return; }
        var dlg = new OpenFolderDialog { Title = "Save to..." };
        if (dlg.ShowDialog(this) != true) return;

        string last = "";
        foreach (var it in sel)
        {
            Status($"Downloading {it.Name}...");
            last = await _adb.PullAsync(_dev.Serial, _path.TrimEnd('/') + "/" + it.Name, dlg.FolderName);
        }
        Status("Done. " + last);
    }
}
