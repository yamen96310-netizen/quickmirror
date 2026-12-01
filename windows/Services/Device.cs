namespace QuickMirror.Services;

public record Device(string Serial, string State, string Model)
{
    public bool IsWifi => Serial.Contains(':') || Serial.StartsWith("adb-");
    public bool IsReady => State == "device";
    public string Title =>
        $"{(IsWifi ? "📶" : "🔌")} {Model} ({Serial}) - {State switch
        {
            "device" => "ready",
            "unauthorized" => "accept prompt on phone",
            "offline" => "offline",
            _ => State
        }}";
}
