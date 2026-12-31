using System.Diagnostics;
using Newtonsoft.Json;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.Services;

public class JsonSettingsService : ISettingsService
{
    public sealed record InitialSettings(int? MediaVolume, bool? ShowDefaultSubtitles);

    private const string SettingsFileName = "settings.json";
    private readonly string _settingsFilePath;
    private readonly object _lock = new();
    private SettingsData _data;

    public JsonSettingsService(string? baseDirectory = null, Func<InitialSettings?>? legacySettingsProvider = null)
    {
        string directory = baseDirectory ?? AppStoragePaths.GetAppDataDirectory();
        Directory.CreateDirectory(directory);
        _settingsFilePath = Path.Combine(directory, SettingsFileName);
        _data = Load(legacySettingsProvider);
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

    private SettingsData Load(Func<InitialSettings?>? legacySettingsProvider)
    {
        bool fileExists = File.Exists(_settingsFilePath);
        if (fileExists)
        {
            try
            {
                string json = File.ReadAllText(_settingsFilePath);
                SettingsData? parsed = JsonConvert.DeserializeObject<SettingsData>(json);
                if (parsed is not null)
                {
                    parsed.MediaVolume = Math.Clamp(parsed.MediaVolume, 0, 100);
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to load settings.json, falling back to defaults: {ex.Message}");
            }
        }

        SettingsData initial = new();
        if (!fileExists && legacySettingsProvider is not null)
        {
            try
            {
                InitialSettings? legacy = legacySettingsProvider();
                if (legacy is not null)
                {
                    if (legacy.MediaVolume.HasValue)
                    {
                        initial.MediaVolume = Math.Clamp(legacy.MediaVolume.Value, 0, 100);
                    }

                    if (legacy.ShowDefaultSubtitles.HasValue)
                    {
                        initial.ShowDefaultSubtitles = legacy.ShowDefaultSubtitles.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to import legacy settings, using defaults: {ex.Message}");
            }
        }

        _data = initial;
        SaveLocked();
        return initial;
    }

    private void SaveLocked()
    {
        string tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string json = JsonConvert.SerializeObject(_data, Formatting.Indented);
            File.WriteAllText(tempPath, json);
            const int maxReplaceAttempts = 5;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, _settingsFilePath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < maxReplaceAttempts && (ex is IOException or UnauthorizedAccessException))
                {
                    Thread.Sleep(10 * attempt);
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to persist settings.json: {ex.Message}");
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of orphaned temp files.
            }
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
