using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Timers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Abstractions.Serialization;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using Timer = System.Timers.Timer;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class VideoPlayerPageViewModel : ObservableObject, IDisposable, INavigable
{
    private readonly IMediaPlaybackService _playback;
    private readonly IGraphService _graph;
    private readonly ISettingsService _settings;
    private readonly IMediaSessionState _mediaSessionState;
    private readonly INavigationService _navigationService;
    private readonly IUiDispatcher _dispatcher;

    /// <summary>
    /// Fires when the temporary OneDrive download URL has likely expired (two minutes).
    /// </summary>
    private readonly Timer _reloadIntervalTimer = new();

    /// <summary>
    /// Single-shot timer to hide the filename overlay shortly after playback starts.
    /// </summary>
    private readonly Timer _fileNameOverlayTimer = new() { AutoReset = false };

    private readonly object _volumeLocker = new();
    private bool _volumeUpdated;
    private bool _disposed;
    private bool _isFirstPlaying = true;
    private bool _isReloading;
    private bool _invalidOneDriveSession;
    private MediaWrapper? _mediaWrapper;
    private int _mediaListIndex = -1;

    private long _timeLineValue;
    private long _videoLength;
    private int _mediaVolumeLevel;
    private string _volumeButtonFontIcon = "\xE992";
    private string? _fileName;
    private bool _isFileNameOverlayVisible;
    private string _playPauseButtonFontIcon = "\xE768";
    private bool _isMediaControlGridVisible = true;
    private bool _isPreviousMediaButtonVisible;
    private bool _isNextMediaButtonVisible;
    private bool _isBackBtnEnabled = true;
    private MediaTrack? _selectedSubtitleTrack;
    private ObservableCollection<MediaTrack> _subtitleTracks = new();
    private MediaTrack? _selectedAudioTrack;
    private ObservableCollection<MediaTrack> _audioTracks = new();

    public bool IsSeeking { get; set; }

    public IAsyncRelayCommand<string[]?> InitializePlaybackCommand { get; }
    public IRelayCommand StartedDraggingThumbCommand { get; }
    public IRelayCommand StoppedDraggingThumbCommand { get; }
    public IRelayCommand ChangePlayingStateCommand { get; }
    public IRelayCommand SeekedCommand { get; }
    public IAsyncRelayCommand ReloadCurrentMediaCommand { get; }
    public IRelayCommand StopMediaCommand { get; }
    public IRelayCommand<double> SeekBackwardCommand { get; }
    public IRelayCommand<double> SeekForwardCommand { get; }
    public IAsyncRelayCommand PlayPreviousVideoCommand { get; }
    public IAsyncRelayCommand PlayNextVideoCommand { get; }

    public long TimeLineValue
    {
        get => _timeLineValue;
        set => SetProperty(ref _timeLineValue, value);
    }

    public long VideoLength
    {
        get => _videoLength;
        set => SetProperty(ref _videoLength, value);
    }

    public int MediaVolumeLevel
    {
        get => _mediaVolumeLevel;
        set
        {
            SetMediaVolume(value);
            SetProperty(ref _mediaVolumeLevel, value);
        }
    }

    public string VolumeButtonFontIcon
    {
        get => _volumeButtonFontIcon;
        set => SetProperty(ref _volumeButtonFontIcon, value);
    }

    public string? FileName
    {
        get => _fileName;
        private set => SetProperty(ref _fileName, value);
    }

    public bool IsFileNameOverlayVisible
    {
        get => _isFileNameOverlayVisible;
        set => SetProperty(ref _isFileNameOverlayVisible, value);
    }

    public string PlayPauseButtonFontIcon
    {
        get => _playPauseButtonFontIcon;
        set => SetProperty(ref _playPauseButtonFontIcon, value);
    }

    public bool IsMediaControlGridVisible
    {
        get => _isMediaControlGridVisible;
        set => SetProperty(ref _isMediaControlGridVisible, value);
    }

    public bool IsPreviousMediaButtonVisible
    {
        get => _isPreviousMediaButtonVisible;
        set => SetProperty(ref _isPreviousMediaButtonVisible, value);
    }

    public bool IsNextMediaButtonVisible
    {
        get => _isNextMediaButtonVisible;
        set => SetProperty(ref _isNextMediaButtonVisible, value);
    }

    public bool IsBackBtnEnabled
    {
        get => _isBackBtnEnabled;
        set => SetProperty(ref _isBackBtnEnabled, value);
    }

    public MediaTrack? SelectedSubtitleTrack
    {
        get => _selectedSubtitleTrack;
        set
        {
            SetProperty(ref _selectedSubtitleTrack, value);
            if (value.HasValue && _playback.IsInitialized)
            {
                _playback.SetSubtitleTrack(value.Value.Id);
            }
        }
    }

    public ObservableCollection<MediaTrack> SubtitleTracks
    {
        get => _subtitleTracks;
        set => SetProperty(ref _subtitleTracks, value);
    }

    public MediaTrack? SelectedAudioTrack
    {
        get => _selectedAudioTrack;
        set
        {
            SetProperty(ref _selectedAudioTrack, value);
            if (value.HasValue && _playback.IsInitialized)
            {
                _playback.SetAudioTrack(value.Value.Id);
            }
        }
    }

    public ObservableCollection<MediaTrack> AudioTracks
    {
        get => _audioTracks;
        set => SetProperty(ref _audioTracks, value);
    }

    public VideoPlayerPageViewModel(
        IMediaPlaybackService playback,
        IGraphService graph,
        ISettingsService settings,
        IMediaSessionState mediaSessionState,
        INavigationService navigationService,
        IUiDispatcher dispatcher)
    {
        _playback = playback;
        _graph = graph;
        _settings = settings;
        _mediaSessionState = mediaSessionState;
        _navigationService = navigationService;
        _dispatcher = dispatcher;

        InitializePlaybackCommand = new AsyncRelayCommand<string[]?>(InitializePlaybackAsync);
        StartedDraggingThumbCommand = new RelayCommand(StartedDraggingThumb);
        StoppedDraggingThumbCommand = new RelayCommand(StoppedDraggingThumb);
        ChangePlayingStateCommand = new RelayCommand(ChangePlayingState);
        SeekedCommand = new RelayCommand(Seeked);
        ReloadCurrentMediaCommand = new AsyncRelayCommand(ReloadCurrentMediaAsync);
        StopMediaCommand = new RelayCommand(StopMedia);
        SeekBackwardCommand = new RelayCommand<double>(SeekBackward);
        SeekForwardCommand = new RelayCommand<double>(SeekForward);
        PlayPreviousVideoCommand = new AsyncRelayCommand(PlayPreviousVideoAsync);
        PlayNextVideoCommand = new AsyncRelayCommand(PlayNextVideoAsync);
    }

    public async Task InitializePlaybackAsync(string[]? platformOptions)
    {
        if (_disposed || _playback.IsInitialized)
        {
            return;
        }

        VideoLength = 0;
        PlayPauseButtonFontIcon = "\xE768";

        _playback.Initialize(platformOptions);

        _playback.Playing += MediaPlayer_Playing;
        _playback.Paused += MediaPlayer_Paused;
        _playback.TimeChanged += MediaPlayer_TimeChanged;
        _playback.MediaChanged += MediaPlayer_MediaChanged;
        _playback.VolumeChanged += UpdateInitialVolume;
        _reloadIntervalTimer.Elapsed += ReloadIntervalTimer_Elapsed;
        _fileNameOverlayTimer.Elapsed += FileNameOverlayTimer_Elapsed;

        await PlayMediaAsync();
    }

    /// <summary>
    /// Applies the saved volume once after LibVLC emits its first volume event.
    /// </summary>
    private void UpdateInitialVolume(object? sender, EventArgs e)
    {
        lock (_volumeLocker)
        {
            if (_volumeUpdated)
            {
                return;
            }
            _volumeUpdated = true;
        }

        _dispatcher.Enqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            _playback.VolumeChanged -= UpdateInitialVolume;
            MediaVolumeLevel = _settings.MediaVolume;
            IsBackBtnEnabled = true;
        });
    }

    private async void MediaPlayer_Playing(object? sender, EventArgs e)
    {
        try
        {
            await HandleMediaPlayingAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected if the UI dispatcher shuts down while the window is closing.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MediaPlayer_Playing failed: {ex}");
        }
    }

    internal Task HandleMediaPlayingAsync()
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        Debug.WriteLine($"{DateTime.Now:hh:mm:ss.fff}: Media is playing");

        // Run track queries and UI updates through the UI dispatcher so they stay off the LibVLC
        // callback thread while remaining serialized with playback disposal on the UI thread.
        return _dispatcher.EnqueueAsync(() =>
        {
            if (_disposed || !_playback.IsInitialized)
            {
                return;
            }

            if (_isFirstPlaying || _isReloading)
            {
                IReadOnlyList<MediaTrack> subtitleTracks = _playback.GetEmbeddedSubtitleTracks();
                MediaTrack? selectedSubtitleTrack = _playback.GetPreferredSubtitleTrack();
                IReadOnlyList<MediaTrack> audioTracks = _playback.GetEmbeddedAudioTracks();
                MediaTrack? selectedAudioTrack = _playback.GetPreferredAudioTrack();

                if (_isFirstPlaying)
                {
                    _isFirstPlaying = false;
                }

                if (_isReloading)
                {
                    _isReloading = false;

                    if (_selectedSubtitleTrack.HasValue)
                    {
                        int prevSubId = _selectedSubtitleTrack.Value.Id;
                        MediaTrack match = subtitleTracks.FirstOrDefault(t => t.Id == prevSubId);
                        if (!string.IsNullOrEmpty(match.Name))
                        {
                            selectedSubtitleTrack = match;
                        }
                    }

                    if (_selectedAudioTrack.HasValue)
                    {
                        int prevAudioId = _selectedAudioTrack.Value.Id;
                        MediaTrack match = audioTracks.FirstOrDefault(t => t.Id == prevAudioId);
                        if (!string.IsNullOrEmpty(match.Name))
                        {
                            selectedAudioTrack = match;
                        }
                    }
                }

                SubtitleTracks.Clear();
                foreach (MediaTrack track in subtitleTracks)
                {
                    SubtitleTracks.Add(track);
                }

                AudioTracks.Clear();
                foreach (MediaTrack track in audioTracks)
                {
                    AudioTracks.Add(track);
                }

                SelectedSubtitleTrack = selectedSubtitleTrack;
                SelectedAudioTrack = selectedAudioTrack;
            }

            VideoLength = _playback.Length;
            PlayPauseButtonFontIcon = "\xE769";
        });
    }

    private void MediaPlayer_Paused(object? sender, EventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (!_disposed)
            {
                PlayPauseButtonFontIcon = "\xE768";
            }
        });
    }

    private void MediaPlayer_TimeChanged(object? sender, EventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (!_disposed && !IsSeeking && _playback.IsInitialized)
            {
                TimeLineValue = _playback.Time;
            }
        });
    }

    private void MediaPlayer_MediaChanged(object? sender, EventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (!_disposed && !_isReloading)
            {
                _isFirstPlaying = true;
            }
        });
    }

    private void ReloadIntervalTimer_Elapsed(object? sender, ElapsedEventArgs e)
    {
        MarkSessionExpired();
    }

    internal void MarkSessionExpired()
    {
        _invalidOneDriveSession = true;
    }

    internal bool IsSessionExpired => _invalidOneDriveSession;
    internal bool IsReloading => _isReloading;

    private void FileNameOverlayTimer_Elapsed(object? sender, ElapsedEventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (!_disposed)
            {
                IsFileNameOverlayVisible = false;
            }
        });
    }

    private async Task<string?> RetrieveDownloadUrlAsync(MediaWrapper mediaWrapper)
    {
        DriveItem? driveItem = await _graph.GetItemInformationAsync(
            mediaWrapper.DriveId,
            mediaWrapper.CachedDriveItem.ItemId);

        if (driveItem?.AdditionalData is not null
            && driveItem.AdditionalData.TryGetValue("@microsoft.graph.downloadUrl", out object? urlObj))
        {
            return urlObj switch
            {
                string url => url,
                UntypedString untypedUrl => untypedUrl.GetValue(),
                _ => null
            };
        }

        return null;
    }

    private async Task<bool> PlayMediaAsync(long startTimeMs = 0, bool isReload = false)
    {
        if (_mediaWrapper is null || _disposed)
        {
            return false;
        }

        CheckPreviousNextMediaInList();

        if (!isReload)
        {
            FileName = _mediaWrapper.CachedDriveItem.Name;
            IsFileNameOverlayVisible = true;

            _fileNameOverlayTimer.Interval = 5 * 1000;
            _fileNameOverlayTimer.Start();
        }

        string? mediaDownloadUrl;
        try
        {
            mediaDownloadUrl = await RetrieveDownloadUrlAsync(_mediaWrapper);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"PlayMediaAsync: Failed to retrieve download URL: {ex.Message}");
            return false;
        }

        if (string.IsNullOrEmpty(mediaDownloadUrl) || _disposed || !_playback.IsInitialized)
        {
            Debug.WriteLine("PlayMediaAsync: Unable to start media playback.");
            return false;
        }

        _invalidOneDriveSession = false;
        _reloadIntervalTimer.Interval = 2 * 60 * 1000;
        _reloadIntervalTimer.Start();

        _playback.Play(new Uri(mediaDownloadUrl), startTimeMs);
        return true;
    }

    private void SetMediaVolume(int volumeLevel)
    {
        if (!_playback.IsInitialized)
        {
            return;
        }

        _settings.MediaVolume = volumeLevel;
        _playback.Volume = volumeLevel;
        UpdateVolumeButtonFontIcon(volumeLevel);
    }

    private void UpdateVolumeButtonFontIcon(int volumeLevel)
    {
        string icon = volumeLevel switch
        {
            <= 25 => "\xE992",
            <= 50 => "\xE993",
            <= 75 => "\xE994",
            _ => "\xE995"
        };

        if (!VolumeButtonFontIcon.Equals(icon, StringComparison.Ordinal))
        {
            VolumeButtonFontIcon = icon;
        }
    }

    public void StartedDraggingThumb() => IsSeeking = true;

    public void StoppedDraggingThumb() => IsSeeking = false;

    private void Seeked() => SetVideoTime(TimeLineValue);

    public void SeekBackward(double ms)
    {
        if (_playback.IsInitialized)
        {
            SetVideoTime(Math.Max(0, _playback.Time - ms));
        }
    }

    public void SeekForward(double ms)
    {
        if (_playback.IsInitialized)
        {
            SetVideoTime(_playback.Time + ms);
        }
    }

    private void SetVideoTime(double timeMs)
    {
        if (!_playback.IsInitialized)
        {
            return;
        }

        long targetTimeMs = Convert.ToInt64(Math.Max(0, timeMs));
        if (_invalidOneDriveSession)
        {
            Debug.WriteLine(" + OneDrive link expired. Reloading media.");
            TimeLineValue = targetTimeMs;
            _ = ReloadCurrentMediaAsync(targetTimeMs);
            return;
        }

        _playback.Time = targetTimeMs;
    }

    public Task ReloadCurrentMediaAsync() => ReloadCurrentMediaAsync(TimeLineValue);

    public async Task ReloadCurrentMediaAsync(long startTimeMs)
    {
        _isReloading = true;
        bool started = await PlayMediaAsync(startTimeMs, isReload: true);
        if (!started)
        {
            _isReloading = false;
        }
    }

    public void ChangePlayingState()
    {
        if (_playback.IsInitialized)
        {
            _playback.SetPause(_playback.IsPlaying);
        }
    }

    public void StopMedia()
    {
        if (_playback.IsInitialized)
        {
            _playback.Stop();
        }

        TimeLineValue = 0;
        Dispose();
        _navigationService.GoBack();
    }

    public async Task PlayPreviousVideoAsync()
    {
        IReadOnlyList<CachedDriveItem> list = _mediaSessionState.PlayableMediaItems;
        if (_mediaWrapper is null || _mediaListIndex - 1 < 0 || _mediaListIndex - 1 >= list.Count)
        {
            return;
        }

        _mediaWrapper.CachedDriveItem = list[--_mediaListIndex];
        await PlayMediaAsync();
    }

    public async Task PlayNextVideoAsync()
    {
        IReadOnlyList<CachedDriveItem> list = _mediaSessionState.PlayableMediaItems;
        if (_mediaWrapper is null || _mediaListIndex + 1 < 0 || _mediaListIndex + 1 >= list.Count)
        {
            return;
        }

        _mediaWrapper.CachedDriveItem = list[++_mediaListIndex];
        await PlayMediaAsync();
    }

    private void CheckPreviousNextMediaInList()
    {
        int count = _mediaSessionState.PlayableMediaItems.Count;
        IsPreviousMediaButtonVisible = _mediaListIndex > 0;
        IsNextMediaButtonVisible = _mediaListIndex >= 0 && (_mediaListIndex + 1) < count;
    }

    public void Activate(object? parameter)
    {
        if (parameter is not MediaWrapper wrapper)
        {
            return;
        }

        _mediaWrapper = wrapper;
        IReadOnlyList<CachedDriveItem> list = _mediaSessionState.PlayableMediaItems;
        _mediaListIndex = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].ItemId, wrapper.CachedDriveItem.ItemId, StringComparison.Ordinal))
            {
                _mediaListIndex = i;
                break;
            }
        }

        CheckPreviousNextMediaInList();
    }

    public void Deactivate(object? parameter)
    {
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _playback.Playing -= MediaPlayer_Playing;
        _playback.Paused -= MediaPlayer_Paused;
        _playback.TimeChanged -= MediaPlayer_TimeChanged;
        _playback.MediaChanged -= MediaPlayer_MediaChanged;
        _playback.VolumeChanged -= UpdateInitialVolume;

        _reloadIntervalTimer.Elapsed -= ReloadIntervalTimer_Elapsed;
        _fileNameOverlayTimer.Elapsed -= FileNameOverlayTimer_Elapsed;
        _reloadIntervalTimer.Stop();
        _fileNameOverlayTimer.Stop();
        _reloadIntervalTimer.Dispose();
        _fileNameOverlayTimer.Dispose();

        _playback.Dispose();
        GC.SuppressFinalize(this);
    }
}
