using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Core.Tests;

public class SettingsPageViewModelTests
{
    [Fact]
    public async Task ClearCacheCommand_ClearsCache_DisablesWhileRunning_AndReportsStatus()
    {
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeCacheService cacheService = new() { ClearAction = () => gate.Task };

        SettingsPageViewModel vm = new(
            new FakeSettingsService(),
            cacheService,
            new FakeAppInfoService(),
            new FakeNavigationService(),
            new FakeDialogService());

        Assert.True(vm.IsClearCacheEnabled);
        Assert.True(vm.ToMainPageCommand.CanExecute(null));
        Assert.Equal(string.Empty, vm.CacheStatusMessage);

        Task clearTask = vm.ClearCacheCommand.ExecuteAsync(null);
        Assert.False(vm.IsClearCacheEnabled);
        Assert.False(vm.ClearCacheCommand.CanExecute(null));
        Assert.False(vm.ToMainPageCommand.CanExecute(null));

        gate.SetResult();
        await clearTask;

        Assert.Equal(1, cacheService.ClearCallCount);
        Assert.True(vm.IsClearCacheEnabled);
        Assert.True(vm.ToMainPageCommand.CanExecute(null));
        Assert.Equal("Cache cleared.", vm.CacheStatusMessage);
    }

    [Fact]
    public async Task ClearCacheCommand_ReportsFailure_AndReEnablesButtonWhenClearThrows()
    {
        FakeCacheService cacheService = new()
        {
            ClearAction = () => Task.FromException(new IOException("Disk busy"))
        };

        SettingsPageViewModel vm = new(
            new FakeSettingsService(),
            cacheService,
            new FakeAppInfoService(),
            new FakeNavigationService(),
            new FakeDialogService());

        await vm.ClearCacheCommand.ExecuteAsync(null);

        Assert.True(vm.IsClearCacheEnabled);
        Assert.Equal("Failed to clear cache.", vm.CacheStatusMessage);
    }

    private sealed class FakeSettingsService : ISettingsService
    {
        public int MediaVolume { get; set; } = 100;
        public bool ShowDefaultSubtitles { get; set; } = true;
        public void Flush() { }
    }

    private sealed class FakeAppInfoService : IAppInfoService
    {
        public string DisplayName => "Cloud Player for OneDrive";
        public string Version => "1.3.0.0";
    }

    private sealed class FakeNavigationService : INavigationService
    {
        public bool CanGoBack => false;

        public bool GoBack()
        {
            return false;
        }

        public bool Navigate(AppPage page, object? parameter = null)
        {
            return true;
        }
    }

    private sealed class FakeDialogService : IDialogService
    {
        public Task ShowInfoAsync(string title, string content, string closeButtonText = "Ok")
        {
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCacheService : IOneDriveCacheService
    {
        public int ClearCallCount { get; private set; }
        public Func<Task>? ClearAction { get; set; }

        public event EventHandler<DrivesRefreshedEventArgs>? DrivesRefreshed { add { } remove { } }
        public event EventHandler<FolderRefreshedEventArgs>? FolderRefreshed { add { } remove { } }
        public event EventHandler? CacheCleared { add { } remove { } }

        public Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<CachedDrive>> GetDrivesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CachedDrive>>(Array.Empty<CachedDrive>());
        }

        public Task<IReadOnlyList<CachedDrive>> RefreshDrivesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CachedDrive>>(Array.Empty<CachedDrive>());
        }

        public Task<IReadOnlyList<CachedDriveItem>?> GetFolderItemsAsync(CachedDrive drive, string folderItemId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CachedDriveItem>?>(null);
        }

        public Task<IReadOnlyList<CachedDriveItem>?> RefreshFolderItemsAsync(CachedDrive drive, string folderItemId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<CachedDriveItem>?>(null);
        }

        public async Task ClearCurrentUserCacheAsync(CancellationToken cancellationToken = default)
        {
            ClearCallCount++;
            if (ClearAction is not null)
            {
                await ClearAction();
            }
        }

        public Task FlushAsync(CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        public void ResetSession() { }
        public void Dispose() { }
    }
}
