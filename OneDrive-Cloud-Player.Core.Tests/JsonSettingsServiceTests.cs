using OneDrive_Cloud_Player.Core.Services;

namespace OneDrive_Cloud_Player.Core.Tests;

public class JsonSettingsServiceTests : IDisposable
{
    private readonly string _tempDir;

    public JsonSettingsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ocp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void Defaults_AreCreatedAndPersisted()
    {
        JsonSettingsService service = new(_tempDir);

        Assert.Equal(100, service.MediaVolume);
        Assert.True(service.ShowDefaultSubtitles);
        Assert.True(File.Exists(Path.Combine(_tempDir, "settings.json")));
    }

    [Fact]
    public void Updates_PersistAcrossInstances_AndClampVolume()
    {
        using JsonSettingsService writer = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(20));
        writer.MediaVolume = 150;
        writer.ShowDefaultSubtitles = false;
        writer.Flush();

        using JsonSettingsService reader = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(20));
        Assert.Equal(100, reader.MediaVolume);
        Assert.False(reader.ShowDefaultSubtitles);

        reader.MediaVolume = -10;
        reader.Flush();
        using JsonSettingsService readerAfterClamp = new(_tempDir);
        Assert.Equal(0, readerAfterClamp.MediaVolume);
    }

    [Fact]
    public void CorruptSettingsFile_FallsBackToDefaults()
    {
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{ not-valid-json");

        using JsonSettingsService service = new(_tempDir);

        Assert.Equal(100, service.MediaVolume);
        Assert.True(service.ShowDefaultSubtitles);
    }

    [Fact]
    public void ExistingLegacySettingsJson_LoadsWithCaseInsensitiveKeysAndDefaultsForMissingFields()
    {
        File.WriteAllText(
            Path.Combine(_tempDir, "settings.json"),
            """
            {
              "MediaVolume": 33
            }
            """);

        using JsonSettingsService service = new(_tempDir);

        Assert.Equal(33, service.MediaVolume);
        Assert.True(service.ShowDefaultSubtitles);
    }

    [Fact]
    public void LegacySettingsProvider_ImportsOnceWhenFileDoesNotExist()
    {
        int providerCalls = 0;
        using JsonSettingsService firstRun = new(_tempDir, () =>
        {
            providerCalls++;
            return new JsonSettingsService.InitialSettings(MediaVolume: 42, ShowDefaultSubtitles: false);
        });

        Assert.Equal(1, providerCalls);
        Assert.Equal(42, firstRun.MediaVolume);
        Assert.False(firstRun.ShowDefaultSubtitles);

        using JsonSettingsService secondRun = new(_tempDir, () =>
        {
            providerCalls++;
            return new JsonSettingsService.InitialSettings(MediaVolume: 99, ShowDefaultSubtitles: true);
        });

        Assert.Equal(1, providerCalls);
        Assert.Equal(42, secondRun.MediaVolume);
        Assert.False(secondRun.ShowDefaultSubtitles);
    }

    [Fact]
    public async Task RapidVolumeChanges_CoalesceAndPersistOffCallingThread()
    {
        using JsonSettingsService service = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(80));

        for (int i = 1; i <= 50; i++)
        {
            service.MediaVolume = i;
        }

        // In-memory state updates immediately without synchronously writing for every step.
        Assert.Equal(50, service.MediaVolume);
        Assert.Equal(0, service.PersistCount);

        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (service.PersistCount == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.Equal(1, service.PersistCount);

        using JsonSettingsService reader = new(_tempDir);
        Assert.Equal(50, reader.MediaVolume);
    }

    [Fact]
    public void SeparateInstances_MergeDistinctPreferencesWithoutOverwritingEachOther()
    {
        using JsonSettingsService playerA = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(20));
        using JsonSettingsService playerB = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(20));

        // Player A disables subtitles; Player B (with its stale startup snapshot) changes volume.
        playerA.ShowDefaultSubtitles = false;
        playerA.Flush();

        playerB.MediaVolume = 35;
        playerB.Flush();

        using JsonSettingsService reader = new(_tempDir);
        Assert.Equal(35, reader.MediaVolume);
        Assert.False(reader.ShowDefaultSubtitles);
    }

    [Fact]
    public async Task SeparateInstances_UseUniqueTempFilesDuringConcurrentWrites()
    {
        using JsonSettingsService first = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(5));
        using JsonSettingsService second = new(_tempDir, saveDebounceDelay: TimeSpan.FromMilliseconds(5));

        Task[] tasks =
        [
            Task.Run(() =>
            {
                for (int i = 1; i <= 20; i++)
                {
                    first.MediaVolume = i;
                    first.Flush();
                }
            }),
            Task.Run(() =>
            {
                for (int i = 21; i <= 40; i++)
                {
                    second.MediaVolume = i;
                    second.Flush();
                }
            })
        ];

        await Task.WhenAll(tasks);

        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
        using JsonSettingsService reader = new(_tempDir);
        Assert.InRange(reader.MediaVolume, 1, 40);
    }

    [Fact]
    public void FailedPersist_RestoresPendingFieldsForLaterFlush_WithoutOverwritingNewerEdits()
    {
        using JsonSettingsService service = new(
            baseDirectory: _tempDir,
            legacySettingsProvider: null,
            saveDebounceDelay: TimeSpan.FromHours(1),
            maxLockAttempts: 2);

        string lockFilePath = Path.Combine(_tempDir, "settings.json.lock");
        using (FileStream externalLock = new(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            service.MediaVolume = 42;
            service.ShowDefaultSubtitles = false;

            // Transient failure while external lock is held.
            service.Flush();
            Assert.Equal(0, service.PersistCount);

            // Newer volume edit arrives after the failure; subtitle preference remains untouched.
            service.MediaVolume = 77;
            service.Flush();
            Assert.Equal(0, service.PersistCount);
        }

        // Storage recovers; subsequent flush must persist the newer volume (77) and the restored subtitle change (false).
        service.Flush();
        Assert.Equal(1, service.PersistCount);

        using JsonSettingsService reader = new(_tempDir);
        Assert.Equal(77, reader.MediaVolume);
        Assert.False(reader.ShowDefaultSubtitles);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
