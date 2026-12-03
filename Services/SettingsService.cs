using System.IO;
using System.Text.Json;
using CryoFile.Models;

namespace CryoFile.Services;

/// <summary>
/// Loads and persists lightweight JSON application settings under %APPDATA%\CryoFile.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly string DefaultSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CryoFile",
        "settings.json");

    private readonly object _gate = new();
    private readonly string _settingsPath;

    public static SettingsService Instance { get; } = new(DefaultSettingsPath);

    public SettingsService(string settingsPath)
    {
        _settingsPath = settingsPath;
        Current = LoadCore();
    }

    public AppSettings Current { get; private set; }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_settingsPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tempPath = _settingsPath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(Current, JsonOptions));
                File.Move(tempPath, _settingsPath, overwrite: true);
            }
            catch
            {
            }
        }
    }

    public void Reload()
    {
        lock (_gate)
        {
            Current = LoadCore();
        }
    }

    private AppSettings LoadCore()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath));
                if (loaded is not null)
                {
                    return loaded;
                }
            }
        }
        catch
        {
        }

        return new AppSettings();
    }
}
