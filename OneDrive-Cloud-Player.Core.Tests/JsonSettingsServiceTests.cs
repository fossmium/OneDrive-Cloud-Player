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
        JsonSettingsService writer = new(_tempDir);
        writer.MediaVolume = 150;
        writer.ShowDefaultSubtitles = false;

        JsonSettingsService reader = new(_tempDir);
        Assert.Equal(100, reader.MediaVolume);
        Assert.False(reader.ShowDefaultSubtitles);

        reader.MediaVolume = -10;
        JsonSettingsService readerAfterClamp = new(_tempDir);
        Assert.Equal(0, readerAfterClamp.MediaVolume);
    }

    [Fact]
    public void CorruptSettingsFile_FallsBackToDefaults()
    {
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), "{ not-valid-json");

        JsonSettingsService service = new(_tempDir);

        Assert.Equal(100, service.MediaVolume);
        Assert.True(service.ShowDefaultSubtitles);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
