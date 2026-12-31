namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface ISettingsService
{
    int MediaVolume { get; set; }
    bool ShowDefaultSubtitles { get; set; }
    void Flush();
}
