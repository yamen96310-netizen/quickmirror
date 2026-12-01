using System.IO;
using System.Text.Json;

namespace QuickMirror.Services;

/// <summary>Phones that passed the PIN check, kept in %AppData%\QuickMirror\trusted.json.</summary>
public static class TrustedDevices
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QuickMirror", "trusted.json");

    public static HashSet<string> Load()
    {
        try { return JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }

    public static void Add(string deviceId)
    {
        var set = Load();
        if (!set.Add(deviceId)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(set));
    }
}
