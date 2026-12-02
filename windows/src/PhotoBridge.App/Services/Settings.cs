using System.IO;
using System.Text.Json;

namespace PhotoBridge.App.Services;

/// <summary>User preferences, saved in %LOCALAPPDATA%\PhotoBridge\settings.json.</summary>
public sealed class Settings
{
    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoBridge");

    static string FilePath => Path.Combine(DataFolder, "settings.json");

    public string PcFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    public string? DriveFolder { get; set; }
    public double ThumbnailSize { get; set; } = 170;
    public bool OrganizeByDate { get; set; } = true;
    public string SortOrder { get; set; } = "Newest";
    public string PhoneUploadFolder { get; set; } = @"Pictures\PhotoBridge";

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch { }
        return new Settings();
    }

    public void Save()
    {
        if (App.SmokeTest is not null) return;   // CI smoke test must not change real settings
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}
