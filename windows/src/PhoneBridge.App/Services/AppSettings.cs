using System.Text.Json;
using PhoneBridge.App.Infrastructure;

namespace PhoneBridge.App.Services;

/// <summary>User preferences, saved as JSON next to the other app data.</summary>
public sealed class AppSettings
{
    public bool ShowCallWindow { get; set; } = true;
    public bool RingOnPc { get; set; } = true;
    public bool SmsToasts { get; set; } = true;
    public bool NotificationToasts { get; set; } = true;
    public bool CallToasts { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public List<string> MutedApps { get; set; } = [];

    /// <summary>The Bluetooth phone-line device used for call audio, chosen in Settings.</summary>
    public string? HfpDeviceId { get; set; }
    public string? HfpDeviceName { get; set; }
    public bool HfpEnabled { get; set; } = true;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.Settings))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings)) ?? new AppSettings();
        }
        catch (Exception)
        {
            // Corrupt settings: start from defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        var temp = AppPaths.Settings + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, AppPaths.Settings, overwrite: true);
    }
}
