using System.Diagnostics;

namespace QuickMirror.Services;

public record MirrorOptions(bool StayAwake, bool ScreenOff, bool LowQuality);

public class ScrcpyService
{
    private readonly AdbService _adb;
    private readonly Dictionary<string, Process> _running = new();

    public ScrcpyService(AdbService adb) => _adb = adb;

    public bool IsRunning(string serial) => _running.TryGetValue(serial, out var p) && !p.HasExited;

    public void Start(Device d, MirrorOptions o)
    {
        if (!d.Trusted) return; // never mirror an unknown phone
        if (IsRunning(d.Serial)) return;

        var args = $"-s {d.Serial} --window-title \"{d.Model}\"";
        if (o.StayAwake) args += " --stay-awake";
        if (o.ScreenOff) args += " --turn-screen-off";
        if (o.LowQuality) args += " --max-size 1024 --video-bit-rate 4M";

        var psi = new ProcessStartInfo(_adb.ScrcpyPath, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AdbService.ToolsDir
        };
        psi.Environment["ADB"] = _adb.AdbPath; // make scrcpy use our adb
        var p = Process.Start(psi);
        if (p != null) _running[d.Serial] = p;
    }

    public void StopAll()
    {
        foreach (var p in _running.Values)
            try { if (!p.HasExited) p.Kill(true); } catch { }
        _running.Clear();
    }
}
