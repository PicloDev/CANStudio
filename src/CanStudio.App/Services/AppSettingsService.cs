using System.IO;
using System.Text.Json;
using CanStudio.Models;

namespace CanStudio.Services;

public sealed class AppSettings
{
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public bool IsMaximized { get; set; }
    public List<AdvancedSendItem> AdvancedItems { get; set; } = [];
    public bool? AdvancedFilterEnabled { get; set; }
    public List<AdvancedFilterItem>? AdvancedFilterItems { get; set; }
    public int OperationTabIndex { get; set; }
    public string? AdvancedRepeat { get; set; }
    public string? AdvancedFrameGapMs { get; set; }
    public string? AdvancedBatchGapMs { get; set; }
}

public static class AppSettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CanStudio",
        "settings.json");

    public static AppSettings? Load()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), JsonOptions)
                : null;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(AppSettings settings)
    {
        var directory = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = SettingsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporaryPath, SettingsPath, true);
    }
}
