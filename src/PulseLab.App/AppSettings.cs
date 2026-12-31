using System.IO;
using System.Text.Json;
using PulseLab.Core;

namespace PulseLab.App;

/// <summary>Small persisted preferences. The rate is not kept on purpose, because it belongs to one mouse. PulseLab starts with Auto each time.</summary>
internal sealed class AppSettings
{
    public string PcLoad { get; set; } = RunStore.DefaultLoad;

    /// <summary>The chosen mouse. Null follows the one in use.</summary>
    public string? DeviceIdentity { get; set; }

    /// <summary>windows, dark or light.</summary>
    public string Theme { get; set; } = ThemeManager.Windows;

    /// <summary>Language code from Loc.Languages (en, de, ..., zh-Hant).</summary>
    public string Language { get; set; } = Loc.EnglishCode;

    private static AppSettings? Shared;

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PulseLab", "settings.json");

    public static AppSettings Load()
    {
        if (Shared != null)
        {
            return Shared;
        }

        try
        {
            if (File.Exists(SettingsPath))
            {
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (loaded != null)
                {
                    if (!RunStore.Loads.Contains(loaded.PcLoad))
                    {
                        loaded.PcLoad = RunStore.DefaultLoad;
                    }

                    if (!Loc.Languages.Any(l => l.Code == loaded.Language))
                    {
                        loaded.Language = Loc.EnglishCode;
                    }

                    loaded.Theme = ThemeManager.Normalize(loaded.Theme);

                    Shared = loaded;
                    return Shared;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Corrupt settings fall back to defaults.
        }

        Shared = new AppSettings();
        return Shared;
    }

    public void Save()
    {
        try
        {
            string? directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preferences are best-effort.
        }
    }
}
