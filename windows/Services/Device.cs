namespace QuickMirror.Services;

public record Device(string Serial, string State, string Model, string? DeviceId = null, bool Trusted = false)
{
    public bool IsWifi => Serial.Contains(':') || Serial.StartsWith("adb-");
    public bool IsReady => State == "device";
    public string Title =>
        $"{(IsWifi ? "📶" : "🔌")} {Model} ({Serial}) - {State switch
        {
            "device" => Trusted ? "ready" : "NOT TRUSTED - click Trust phone",
            "unauthorized" => "accept prompt on phone",
            "offline" => "offline",
            _ => State
        }}";
}
