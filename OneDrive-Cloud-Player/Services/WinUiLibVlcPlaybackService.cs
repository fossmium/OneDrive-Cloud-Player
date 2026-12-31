using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using OneDrive_Cloud_Player.Core.Abstractions;
using MediaTrack = OneDrive_Cloud_Player.Core.Models.MediaTrack;

namespace OneDrive_Cloud_Player.Services
{
    /// <summary>
    /// WinUI 3 LibVLCSharp implementation of <see cref="IMediaPlaybackService"/>.
    /// Exposes <see cref="NativeMediaPlayer"/> for binding to WinUI's <c>VideoView</c>.
    /// </summary>
    public sealed class WinUiLibVlcPlaybackService : IMediaPlaybackService, INotifyPropertyChanged
    {
        private readonly ISettingsService _settings;
        private LibVLC? _libVlc;
        private MediaPlayer? _mediaPlayer;
        private bool _disposed;

        public event PropertyChangedEventHandler? PropertyChanged;
        public event EventHandler? Playing;
        public event EventHandler? Paused;
        public event EventHandler? TimeChanged;
        public event EventHandler? MediaChanged;
        public event EventHandler? VolumeChanged;

        public MediaPlayer? NativeMediaPlayer
        {
            get => _mediaPlayer;
            private set
            {
                if (!ReferenceEquals(_mediaPlayer, value))
                {
                    _mediaPlayer = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NativeMediaPlayer)));
                }
            }
        }

        public bool IsInitialized => !_disposed && _libVlc is not null && _mediaPlayer is not null;
        public bool IsPlaying => _mediaPlayer?.IsPlaying ?? false;
        public long Length => _mediaPlayer?.Length ?? 0;

        public long Time
        {
            get => _mediaPlayer?.Time ?? 0;
            set
            {
                if (_mediaPlayer is not null)
                {
                    _mediaPlayer.Time = value;
                }
            }
        }

        public int Volume
        {
            get => _mediaPlayer?.Volume ?? 0;
            set
            {
                if (_mediaPlayer is not null)
                {
                    _mediaPlayer.Volume = value;
                }
            }
        }

        public WinUiLibVlcPlaybackService(ISettingsService settings)
        {
            _settings = settings;
        }

        public void Initialize(string[]? platformOptions = null)
        {
            if (_disposed || IsInitialized)
            {
                return;
            }

            _libVlc = platformOptions is { Length: > 0 }
                ? new LibVLC(platformOptions)
                : new LibVLC();

            MediaPlayer player = new MediaPlayer(_libVlc);
            player.Playing += OnPlaying;
            player.Paused += OnPaused;
            player.TimeChanged += OnTimeChanged;
            player.MediaChanged += OnMediaChanged;
            player.VolumeChanged += OnVolumeChanged;

            NativeMediaPlayer = player;
        }

        public void Play(Uri mediaUri, long startTimeMs = 0)
        {
            if (_libVlc is null || _mediaPlayer is null)
            {
                return;
            }

            using Media media = new Media(_libVlc, mediaUri);
            _mediaPlayer.Play(media);
            if (startTimeMs > 0)
            {
                _mediaPlayer.Time = startTimeMs;
            }
        }

        public void SetPause(bool pause)
        {
            _mediaPlayer?.SetPause(pause);
        }

        public void Stop()
        {
            _mediaPlayer?.Stop();
        }

        public IReadOnlyList<MediaTrack> GetEmbeddedSubtitleTracks()
        {
            if (_mediaPlayer is null)
            {
                return Array.Empty<MediaTrack>();
            }

            TrackDescription[]? descriptions = _mediaPlayer.SpuDescription;
            if (descriptions is null || descriptions.Length == 0)
            {
                return Array.Empty<MediaTrack>();
            }

            return descriptions
                .Select(d => new MediaTrack(d.Id, d.Name ?? string.Empty))
                .ToList();
        }

        public MediaTrack? GetPreferredSubtitleTrack()
        {
            if (_mediaPlayer is null || _mediaPlayer.SpuCount <= 1)
            {
                return null;
            }

            IReadOnlyList<MediaTrack> tracks = GetEmbeddedSubtitleTracks();
            if (tracks.Count == 0)
            {
                return null;
            }

            if (_settings.ShowDefaultSubtitles)
            {
                int currentSpu = _mediaPlayer.Spu;
                foreach (MediaTrack track in tracks)
                {
                    if (track.Id == currentSpu)
                    {
                        return track;
                    }
                }
            }

            // Index 0 in LibVLC is the "Disable" track.
            return tracks[0];
        }

        public void SetSubtitleTrack(int trackId)
        {
            _mediaPlayer?.SetSpu(trackId);
        }

        public IReadOnlyList<MediaTrack> GetEmbeddedAudioTracks()
        {
            if (_mediaPlayer is null)
            {
                return Array.Empty<MediaTrack>();
            }

            TrackDescription[]? descriptions = _mediaPlayer.AudioTrackDescription;
            if (descriptions is null || descriptions.Length == 0)
            {
                return Array.Empty<MediaTrack>();
            }

            return descriptions
                .Select(d => new MediaTrack(d.Id, d.Name ?? string.Empty))
                .ToList();
        }

        public MediaTrack? GetPreferredAudioTrack()
        {
            if (_mediaPlayer is null || _mediaPlayer.AudioTrackCount <= 1)
            {
                return null;
            }

            IReadOnlyList<MediaTrack> tracks = GetEmbeddedAudioTracks();
            return tracks.Count > 1 ? tracks[1] : null;
        }

        public void SetAudioTrack(int trackId)
        {
            _mediaPlayer?.SetAudioTrack(trackId);
        }

        private void OnPlaying(object? sender, EventArgs e) => Playing?.Invoke(this, EventArgs.Empty);
        private void OnPaused(object? sender, EventArgs e) => Paused?.Invoke(this, EventArgs.Empty);
        private void OnTimeChanged(object? sender, MediaPlayerTimeChangedEventArgs e) => TimeChanged?.Invoke(this, EventArgs.Empty);
        private void OnMediaChanged(object? sender, MediaPlayerMediaChangedEventArgs e) => MediaChanged?.Invoke(this, EventArgs.Empty);
        private void OnVolumeChanged(object? sender, MediaPlayerVolumeChangedEventArgs e) => VolumeChanged?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            MediaPlayer? player = _mediaPlayer;
            if (player is not null)
            {
                player.Playing -= OnPlaying;
                player.Paused -= OnPaused;
                player.TimeChanged -= OnTimeChanged;
                player.MediaChanged -= OnMediaChanged;
                player.VolumeChanged -= OnVolumeChanged;
            }

            NativeMediaPlayer = null;
            player?.Dispose();

            _libVlc?.Dispose();
            _libVlc = null;
        }
    }
}
