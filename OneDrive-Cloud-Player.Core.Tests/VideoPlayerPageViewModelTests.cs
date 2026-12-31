using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.Services;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Core.Tests;

public class VideoPlayerPageViewModelTests
{
    [Fact]
    public async Task InitializeAndPlayback_AppliesSavedVolumeAndPreservesTracksOnReload()
    {
        FakePlaybackService playback = new()
        {
            SubtitleTracks =
            [
                new MediaTrack(-1, "Disable"),
                new MediaTrack(2, "English"),
                new MediaTrack(3, "Dutch")
            ],
            PreferredSubtitle = new MediaTrack(2, "English"),
            AudioTracks =
            [
                new MediaTrack(-1, "Disable"),
                new MediaTrack(10, "Japanese"),
                new MediaTrack(11, "English")
            ],
            PreferredAudio = new MediaTrack(10, "Japanese")
        };
        FakeSettingsService settings = new() { MediaVolume = 65, ShowDefaultSubtitles = true };
        MediaSessionState sessionState = new();
        CachedDriveItem ep1 = new() { ItemId = "ep1", Name = "Episode 1.mkv", IsFolder = false };
        CachedDriveItem ep2 = new() { ItemId = "ep2", Name = "Episode 2.mkv", IsFolder = false };
        sessionState.SetCurrentFolderItems([ep1, ep2]);

        FakeNavigationService nav = new();
        using VideoPlayerPageViewModel vm = new(
            playback,
            new FakeGraphService(),
            settings,
            sessionState,
            nav,
            new ImmediateDispatcher());

        vm.Activate(new MediaWrapper(ep1, "drive-1"));
        Assert.True(vm.IsBackBtnEnabled);
        Assert.False(vm.IsPreviousMediaButtonVisible);
        Assert.True(vm.IsNextMediaButtonVisible);

        await vm.InitializePlaybackAsync(["--winrt-swapchain=0x1"]);
        Assert.Equal("https://example.invalid/ep1", playback.LastPlayedUri?.ToString());

        // First volume event initializes saved volume once.
        playback.RaiseVolumeChanged();
        Assert.Equal(65, vm.MediaVolumeLevel);
        Assert.Equal(65, playback.Volume);
        Assert.True(vm.IsBackBtnEnabled);

        // First playing event loads tracks and applies preferred tracks.
        playback.RaisePlaying();
        await WaitUntilAsync(() => vm.SubtitleTracks.Count == 3 && vm.AudioTracks.Count == 3);
        Assert.Equal(2, vm.SelectedSubtitleTrack?.Id);
        Assert.Equal(10, vm.SelectedAudioTrack?.Id);

        // User switches to Dutch subtitles + English audio, then reloads after URL expiry.
        vm.SelectedSubtitleTrack = new MediaTrack(3, "Dutch");
        vm.SelectedAudioTrack = new MediaTrack(11, "English");
        vm.TimeLineValue = 45000;

        int subtitleCallsBeforeReload = playback.SetSubtitleTrackCallCount;
        int audioCallsBeforeReload = playback.SetAudioTrackCallCount;

        await vm.ReloadCurrentMediaAsync();
        Assert.Equal(45000, playback.LastStartTimeMs);

        playback.RaisePlaying();
        await WaitUntilAsync(() =>
            playback.SetSubtitleTrackCallCount > subtitleCallsBeforeReload
            && playback.SetAudioTrackCallCount > audioCallsBeforeReload);
        Assert.Equal(3, playback.LastSetSubtitleTrackId);
        Assert.Equal(11, playback.LastSetAudioTrackId);
        Assert.Equal(3, vm.SelectedSubtitleTrack?.Id);
        Assert.Equal(11, vm.SelectedAudioTrack?.Id);
    }

    [Fact]
    public async Task ExpiredSessionSeek_ReloadsAtRequestedTarget_AndFailedReloadPreservesExpiredState()
    {
        FakePlaybackService playback = new();
        FakeGraphService graph = new();
        MediaSessionState sessionState = new();
        CachedDriveItem ep1 = new() { ItemId = "ep1", Name = "Episode 1.mp4", IsFolder = false };
        sessionState.SetCurrentFolderItems([ep1]);

        using VideoPlayerPageViewModel vm = new(
            playback,
            graph,
            new FakeSettingsService(),
            sessionState,
            new FakeNavigationService(),
            new ImmediateDispatcher());

        vm.Activate(new MediaWrapper(ep1, "drive-1"));
        await vm.InitializePlaybackAsync(null);

        playback.Time = 60_000;
        vm.TimeLineValue = 60_000;
        vm.MarkSessionExpired();

        // Seeking forward 10s when expired must reload at 70s, not 60s.
        vm.SeekForward(10_000);
        await WaitUntilAsync(() => playback.LastStartTimeMs == 70_000 && !vm.IsSessionExpired);
        Assert.Equal(70_000, vm.TimeLineValue);

        // If a subsequent reload fails because no download URL is returned, keep expired state and clear reloading flag.
        graph.ReturnMissingDownloadUrl = true;
        vm.MarkSessionExpired();

        await vm.ReloadCurrentMediaAsync();
        Assert.True(vm.IsSessionExpired);
        Assert.False(vm.IsReloading);
    }

    [Fact]
    public async Task NextPreviousAndStopMedia_RespectBoundsAndNavigateBack()
    {
        FakePlaybackService playback = new();
        MediaSessionState sessionState = new();
        CachedDriveItem ep1 = new() { ItemId = "ep1", Name = "Episode 1.mp4", IsFolder = false };
        CachedDriveItem ep2 = new() { ItemId = "ep2", Name = "Episode 2.mp4", IsFolder = false };
        sessionState.SetCurrentFolderItems([ep1, ep2]);

        FakeNavigationService nav = new();
        using VideoPlayerPageViewModel vm = new(
            playback,
            new FakeGraphService(),
            new FakeSettingsService(),
            sessionState,
            nav,
            new ImmediateDispatcher());

        vm.Activate(new MediaWrapper(ep1, "drive-1"));
        await vm.InitializePlaybackAsync(null);

        await vm.PlayNextVideoAsync();
        Assert.Equal("Episode 2.mp4", vm.FileName);
        Assert.True(vm.IsPreviousMediaButtonVisible);
        Assert.False(vm.IsNextMediaButtonVisible);

        await vm.PlayPreviousVideoAsync();
        Assert.Equal("Episode 1.mp4", vm.FileName);
        Assert.False(vm.IsPreviousMediaButtonVisible);
        Assert.True(vm.IsNextMediaButtonVisible);

        vm.StopMedia();
        Assert.True(playback.StopCalled);
        Assert.True(playback.Disposed);
        Assert.Equal(1, nav.GoBackCalls);
    }

    [Fact]
    public async Task MediaPlayerPlaying_RunsTrackQueriesOnDispatcher_AndSwallowsDispatcherCancellation()
    {
        bool insideDispatcher = false;
        bool queriedTracksInsideDispatcher = false;
        FakePlaybackService playback = new()
        {
            SubtitleTracks = [new MediaTrack(-1, "Disable"), new MediaTrack(2, "English")],
            PreferredSubtitle = new MediaTrack(2, "English"),
            OnTrackQuery = () => queriedTracksInsideDispatcher = insideDispatcher
        };
        MediaSessionState sessionState = new();
        CachedDriveItem ep1 = new() { ItemId = "ep1", Name = "Episode 1.mkv", IsFolder = false };
        sessionState.SetCurrentFolderItems([ep1]);

        TrackingDispatcher dispatcher = new(
            onEnter: () => insideDispatcher = true,
            onExit: () => insideDispatcher = false);

        using VideoPlayerPageViewModel vm = new(
            playback,
            new FakeGraphService(),
            new FakeSettingsService(),
            sessionState,
            new FakeNavigationService(),
            dispatcher);

        vm.Activate(new MediaWrapper(ep1, "drive-1"));
        await vm.InitializePlaybackAsync(null);

        await vm.HandleMediaPlayingAsync();
        Assert.True(queriedTracksInsideDispatcher);
        Assert.Equal(2, vm.SubtitleTracks.Count);

        // Simulate window closing while Playing fires: EnqueueAsync returns a canceled task.
        dispatcher.ReturnCanceled = true;
        playback.RaisePlaying();
        await Task.Delay(50);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(predicate(), "Timed out waiting for async UI update.");
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action action) => action();
        public Task EnqueueAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task<T> EnqueueAsync<T>(Func<Task<T>> asyncAction) => asyncAction();
    }

    private sealed class TrackingDispatcher(Action onEnter, Action onExit) : IUiDispatcher
    {
        public bool ReturnCanceled { get; set; }

        public void Enqueue(Action action)
        {
            if (ReturnCanceled)
            {
                return;
            }

            onEnter();
            try
            {
                action();
            }
            finally
            {
                onExit();
            }
        }

        public Task EnqueueAsync(Action action)
        {
            if (ReturnCanceled)
            {
                return Task.FromCanceled(new CancellationToken(canceled: true));
            }

            onEnter();
            try
            {
                action();
                return Task.CompletedTask;
            }
            finally
            {
                onExit();
            }
        }

        public Task<T> EnqueueAsync<T>(Func<Task<T>> asyncAction)
        {
            if (ReturnCanceled)
            {
                return Task.FromCanceled<T>(new CancellationToken(canceled: true));
            }

            return asyncAction();
        }
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public int MediaVolume { get; set; } = 100;
        public bool ShowDefaultSubtitles { get; set; } = true;
        public void Flush() { }
    }

    private sealed class FakeNavigationService : INavigationService
    {
        public int GoBackCalls { get; private set; }
        public bool CanGoBack => true;
        public bool GoBack()
        {
            GoBackCalls++;
            return true;
        }

        public bool Navigate(AppPage page, object? parameter = null) => true;
    }

    private sealed class FakeGraphService : IGraphService
    {
        public bool ReturnMissingDownloadUrl { get; set; }

        public Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(string driveId, string itemId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<DriveItem?> GetItemInformationAsync(string driveId, string itemId, CancellationToken cancellationToken = default)
        {
            DriveItem item = new()
            {
                Id = itemId,
                AdditionalData = ReturnMissingDownloadUrl
                    ? new Dictionary<string, object>()
                    : new Dictionary<string, object>
                    {
                        ["@microsoft.graph.downloadUrl"] = $"https://example.invalid/{itemId}"
                    }
            };
            return Task.FromResult<DriveItem?>(item);
        }
    }

    private sealed class FakePlaybackService : IMediaPlaybackService
    {
        public bool IsInitialized { get; private set; }
        public bool IsPlaying { get; private set; }
        public long Length => 120_000;
        public long Time { get; set; }
        public int Volume { get; set; }
        public Uri? LastPlayedUri { get; private set; }
        public long LastStartTimeMs { get; private set; }
        public int? LastSetSubtitleTrackId { get; private set; }
        public int? LastSetAudioTrackId { get; private set; }
        public int SetSubtitleTrackCallCount { get; private set; }
        public int SetAudioTrackCallCount { get; private set; }
        public bool StopCalled { get; private set; }
        public bool Disposed { get; private set; }

        public IReadOnlyList<MediaTrack> SubtitleTracks { get; set; } = Array.Empty<MediaTrack>();
        public MediaTrack? PreferredSubtitle { get; set; }
        public IReadOnlyList<MediaTrack> AudioTracks { get; set; } = Array.Empty<MediaTrack>();
        public MediaTrack? PreferredAudio { get; set; }
        public Action? OnTrackQuery { get; set; }

        public event EventHandler? Playing;
        public event EventHandler? Paused;
        public event EventHandler? TimeChanged;
        public event EventHandler? MediaChanged;
        public event EventHandler? VolumeChanged;

        public void Initialize(string[]? platformOptions = null) => IsInitialized = true;

        public void Play(Uri mediaUri, long startTimeMs = 0)
        {
            LastPlayedUri = mediaUri;
            LastStartTimeMs = startTimeMs;
            IsPlaying = true;
            MediaChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetPause(bool pause)
        {
            IsPlaying = !pause;
            if (pause)
            {
                Paused?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                Playing?.Invoke(this, EventArgs.Empty);
            }
        }

        public void Stop()
        {
            StopCalled = true;
            IsPlaying = false;
        }

        public IReadOnlyList<MediaTrack> GetEmbeddedSubtitleTracks()
        {
            OnTrackQuery?.Invoke();
            return SubtitleTracks;
        }
        public MediaTrack? GetPreferredSubtitleTrack() => PreferredSubtitle;
        public void SetSubtitleTrack(int trackId)
        {
            LastSetSubtitleTrackId = trackId;
            SetSubtitleTrackCallCount++;
        }

        public IReadOnlyList<MediaTrack> GetEmbeddedAudioTracks() => AudioTracks;
        public MediaTrack? GetPreferredAudioTrack() => PreferredAudio;
        public void SetAudioTrack(int trackId)
        {
            LastSetAudioTrackId = trackId;
            SetAudioTrackCallCount++;
        }

        public void RaisePlaying() => Playing?.Invoke(this, EventArgs.Empty);
        public void RaiseVolumeChanged() => VolumeChanged?.Invoke(this, EventArgs.Empty);
        public void RaiseTimeChanged() => TimeChanged?.Invoke(this, EventArgs.Empty);

        public void Dispose()
        {
            Disposed = true;
            IsInitialized = false;
        }
    }
}
