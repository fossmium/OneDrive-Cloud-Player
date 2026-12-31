using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.Services;

public class JsonSettingsService : ISettingsService, IDisposable
{
    public sealed record InitialSettings(int? MediaVolume, bool? ShowDefaultSubtitles);

    private const string SettingsFileName = "settings.json";
    private const string LockFileName = "settings.json.lock";
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _settingsFilePath;
    private readonly string _lockFilePath;
    private readonly TimeSpan _saveDebounceDelay;
    private readonly int _maxLockAttempts;
    private readonly object _stateLock = new();
    private readonly object _persistLock = new();
    private readonly Timer _saveTimer;

    private SettingsData _data;
    private int? _pendingMediaVolume;
    private bool? _pendingShowDefaultSubtitles;
    private bool _disposed;
    private int _persistCount;

    internal int PersistCount => Volatile.Read(ref _persistCount);

    public JsonSettingsService(
        string? baseDirectory = null,
        Func<InitialSettings?>? legacySettingsProvider = null,
        TimeSpan? saveDebounceDelay = null)
        : this(baseDirectory, legacySettingsProvider, saveDebounceDelay, maxLockAttempts: 50)
    {
    }

    internal JsonSettingsService(
        string? baseDirectory,
        Func<InitialSettings?>? legacySettingsProvider,
        TimeSpan? saveDebounceDelay,
        int maxLockAttempts)
    {
        string directory = baseDirectory ?? AppStoragePaths.GetAppDataDirectory();
        Directory.CreateDirectory(directory);
        _settingsFilePath = Path.Combine(directory, SettingsFileName);
        _lockFilePath = Path.Combine(directory, LockFileName);
        _saveDebounceDelay = saveDebounceDelay ?? TimeSpan.FromMilliseconds(250);
        _maxLockAttempts = Math.Max(1, maxLockAttempts);
        _saveTimer = new Timer(_ => PersistPendingChanges(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _data = Load(legacySettingsProvider);
    }

    public int MediaVolume
    {
        get
        {
            lock (_stateLock)
            {
                return _data.MediaVolume;
            }
        }
        set
        {
            int clamped = Math.Clamp(value, 0, 100);
            lock (_stateLock)
            {
                if (_data.MediaVolume == clamped)
                {
                    return;
                }

                _data.MediaVolume = clamped;
                _pendingMediaVolume = clamped;
                ScheduleDebouncedSaveLocked();
            }
        }
    }

    public bool ShowDefaultSubtitles
    {
        get
        {
            lock (_stateLock)
            {
                return _data.ShowDefaultSubtitles;
            }
        }
        set
        {
            lock (_stateLock)
            {
                if (_data.ShowDefaultSubtitles == value)
                {
                    return;
                }

                _data.ShowDefaultSubtitles = value;
                _pendingShowDefaultSubtitles = value;
                ScheduleDebouncedSaveLocked();
            }
        }
    }

    public void Flush()
    {
        lock (_stateLock)
        {
            if (!_disposed)
            {
                _saveTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }

        PersistPendingChanges();
    }

    private void ScheduleDebouncedSaveLocked()
    {
        if (!_disposed)
        {
            _saveTimer.Change(_saveDebounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private SettingsData Load(Func<InitialSettings?>? legacySettingsProvider)
    {
        lock (_persistLock)
        {
            try
            {
                using FileStream lockStream = AcquireCrossProcessLock();
                bool fileExists = File.Exists(_settingsFilePath);
                if (fileExists)
                {
                    SettingsData? parsed = TryReadFromDiskLocked();
                    if (parsed is not null)
                    {
                        return parsed;
                    }
                }

                SettingsData initial = BuildInitialSettings(fileExists, legacySettingsProvider);
                WriteAtomicallyLocked(initial);
                return initial;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to initialize settings.json, using in-memory defaults: {ex.Message}");
                return BuildInitialSettings(fileExists: true, legacySettingsProvider: null);
            }
        }
    }

    private static SettingsData BuildInitialSettings(bool fileExists, Func<InitialSettings?>? legacySettingsProvider)
    {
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

        return initial;
    }

    private void PersistPendingChanges()
    {
        lock (_persistLock)
        {
            while (true)
            {
                int? pendingVolume;
                bool? pendingSubtitles;

                lock (_stateLock)
                {
                    pendingVolume = _pendingMediaVolume;
                    pendingSubtitles = _pendingShowDefaultSubtitles;
                    if (!pendingVolume.HasValue && !pendingSubtitles.HasValue)
                    {
                        return;
                    }

                    _pendingMediaVolume = null;
                    _pendingShowDefaultSubtitles = null;
                }

                if (!TryMergeAndWrite(pendingVolume, pendingSubtitles))
                {
                    RestoreFailedPendingFields(pendingVolume, pendingSubtitles);
                    return;
                }
            }
        }
    }

    private void RestoreFailedPendingFields(int? failedVolume, bool? failedSubtitles)
    {
        lock (_stateLock)
        {
            // Restore only fields that were not superseded by a newer edit while the write ran.
            if (failedVolume.HasValue && !_pendingMediaVolume.HasValue)
            {
                _pendingMediaVolume = failedVolume;
            }

            if (failedSubtitles.HasValue && !_pendingShowDefaultSubtitles.HasValue)
            {
                _pendingShowDefaultSubtitles = failedSubtitles;
            }
        }
    }

    private bool TryMergeAndWrite(int? pendingVolume, bool? pendingSubtitles)
    {
        try
        {
            using FileStream lockStream = AcquireCrossProcessLock();

            // Merge only the changed fields onto the latest on-disk snapshot so concurrent
            // player instances do not overwrite each other's unrelated preferences.
            SettingsData merged = TryReadFromDiskLocked() ?? SnapshotCurrentData();
            if (pendingVolume.HasValue)
            {
                merged.MediaVolume = pendingVolume.Value;
            }

            if (pendingSubtitles.HasValue)
            {
                merged.ShowDefaultSubtitles = pendingSubtitles.Value;
            }

            WriteAtomicallyLocked(merged);
            Interlocked.Increment(ref _persistCount);

            lock (_stateLock)
            {
                if (!_pendingMediaVolume.HasValue)
                {
                    _data.MediaVolume = merged.MediaVolume;
                }

                if (!_pendingShowDefaultSubtitles.HasValue)
                {
                    _data.ShowDefaultSubtitles = merged.ShowDefaultSubtitles;
                }
            }

            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to persist settings.json: {ex.Message}");
            return false;
        }
    }

    private SettingsData SnapshotCurrentData()
    {
        lock (_stateLock)
        {
            return new SettingsData
            {
                MediaVolume = _data.MediaVolume,
                ShowDefaultSubtitles = _data.ShowDefaultSubtitles
            };
        }
    }

    private SettingsData? TryReadFromDiskLocked()
    {
        if (!File.Exists(_settingsFilePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(_settingsFilePath);
            SettingsData? parsed = JsonSerializer.Deserialize<SettingsData>(json, SerializerOptions);
            if (parsed is not null)
            {
                parsed.MediaVolume = Math.Clamp(parsed.MediaVolume, 0, 100);
                return parsed;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to read settings.json: {ex.Message}");
        }

        return null;
    }

    private FileStream AcquireCrossProcessLock()
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return new FileStream(
                    _lockFilePath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (Exception ex) when (attempt < _maxLockAttempts && (ex is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(Math.Min(50, 5 * attempt));
            }
        }
    }

    private void WriteAtomicallyLocked(SettingsData data)
    {
        string tempPath = $"{_settingsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            string json = JsonSerializer.Serialize(data, SerializerOptions);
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
        catch
        {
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

            throw;
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _saveTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _saveTimer.Dispose();
        }

        PersistPendingChanges();
        GC.SuppressFinalize(this);
    }

    private sealed class SettingsData
    {
        [JsonPropertyName("mediaVolume")]
        public int MediaVolume { get; set; } = 100;

        [JsonPropertyName("showDefaultSubtitles")]
        public bool ShowDefaultSubtitles { get; set; } = true;
    }
}
