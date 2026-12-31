using System.Diagnostics;
using Newtonsoft.Json;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.Services;

public class JsonSettingsService : ISettingsService
{
    private const string SettingsFileName = "settings.json";
    private readonly string _settingsFilePath;
    private readonly object _lock = new();
    private SettingsData _data;

    public JsonSettingsService(string? baseDirectory = null)
    {
        string directory = baseDirectory ?? AppStoragePaths.GetAppDataDirectory();
        Directory.CreateDirectory(directory);
        _settingsFilePath = Path.Combine(directory, SettingsFileName);
        _data = Load();
    }

    public int MediaVolume
    {
        get
        {
            lock (_lock)
            {
                return _data.MediaVolume;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            lock (_lock)
            {
                if (_data.MediaVolume == clamped)
                {
                    return;
                }

                _data.MediaVolume = clamped;
                SaveLocked();
            }
        }
    }

    public bool ShowDefaultSubtitles
    {
        get
        {
            lock (_lock)
            {
                return _data.ShowDefaultSubtitles;
            }
        }
        set
        {
            lock (_lock)
            {
                if (_data.ShowDefaultSubtitles == value)
                {
                    return;
                }

                _data.ShowDefaultSubtitles = value;
                SaveLocked();
            }
        }
    }

    private SettingsData Load()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                string json = File.ReadAllText(_settingsFilePath);
                SettingsData? parsed = JsonConvert.DeserializeObject<SettingsData>(json);
                if (parsed is not null)
                {
                    parsed.MediaVolume = Math.Clamp(parsed.MediaVolume, 0, 100);
                    return parsed;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load settings.json, falling back to defaults: {ex.Message}");
        }

        SettingsData defaults = new();
        _data = defaults;
        SaveLocked();
        return defaults;
    }

    private void SaveLocked()
    {
        try
        {
            string tempPath = _settingsFilePath + ".tmp";
            string json = JsonConvert.SerializeObject(_data, Formatting.Indented);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to persist settings.json: {ex.Message}");
        }
    }

    private sealed class SettingsData
    {
        [JsonProperty("mediaVolume")]
        public int MediaVolume { get; set; } = 100;

        [JsonProperty("showDefaultSubtitles")]
        public bool ShowDefaultSubtitles { get; set; } = true;
    }
}
