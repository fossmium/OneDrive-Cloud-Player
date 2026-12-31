using OneDrive_Cloud_Player.Core.Models;

namespace OneDrive_Cloud_Player.Core.Abstractions;

/// <summary>
/// Platform-agnostic media playback and track management contract.
/// </summary>
public interface IMediaPlaybackService : IDisposable
{
    bool IsInitialized { get; }
    bool IsPlaying { get; }
    long Length { get; }
    long Time { get; set; }
    int Volume { get; set; }

    event EventHandler? Playing;
    event EventHandler? Paused;
    event EventHandler? TimeChanged;
    event EventHandler? MediaChanged;
    event EventHandler? VolumeChanged;

    void Initialize(string[]? platformOptions = null);
    void Play(Uri mediaUri, long startTimeMs = 0);
    void SetPause(bool pause);
    void Stop();

    IReadOnlyList<MediaTrack> GetEmbeddedSubtitleTracks();
    MediaTrack? GetPreferredSubtitleTrack();
    void SetSubtitleTrack(int trackId);

    IReadOnlyList<MediaTrack> GetEmbeddedAudioTracks();
    MediaTrack? GetPreferredAudioTrack();
    void SetAudioTrack(int trackId);
}
