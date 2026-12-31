using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.Services;
using OneDrive_Cloud_Player.Core.ViewModels;

namespace OneDrive_Cloud_Player.Core.Tests;

public class MainPageViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public MainPageViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ocp-mainvm-tests-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task LoadChildrenFromDriveAsync_DiscardsStaleResponseWhenDriveChangesOutOfOrder()
    {
        TaskCompletionSource<IReadOnlyList<DriveItem>?> driveAGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<DriveItem>?> driveBGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-a", "root-a"),
            SharedDrives = [CreateSharedDrive("drive-b", "root-b", "Drive B")],
            ChildrenFactory = (driveId, _) => driveId switch
            {
                "drive-a" => driveAGate.Task,
                "drive-b" => driveBGate.Task,
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, MediaSessionState sessionState, FakeNavigationService nav, OneDriveCacheService cacheService) =
            await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            await vm.GetDrivesAsync();
            CachedDrive driveA = vm.DriveList![0];
            CachedDrive driveB = vm.DriveList![1];

            // Select Drive A (slow request), then switch to Drive B (completes first).
            vm.SelectedDriveFolder = driveA;
            vm.SelectedDriveFolder = driveB;

            driveBGate.SetResult(CreateMediaPage("vid-b", "b.mp4", "root-b"));
            await WaitUntilAsync(() => vm.ExplorerItemsList is [{ ItemId: "vid-b" }]);

            // Now stale Drive A completes out of order; it must be ignored.
            driveAGate.SetResult(CreateMediaPage("vid-a", "a.mp4", "root-a"));
            await Task.Delay(50);

            CachedDriveItem displayed = Assert.Single(vm.ExplorerItemsList!);
            Assert.Equal("vid-b", displayed.ItemId);
            Assert.Equal("vid-b", Assert.Single(sessionState.PlayableMediaItems).ItemId);

            // Playing the selected item must pass Drive B's ID, not stale Drive A's ID.
            vm.SelectedExplorerItem = displayed;
            await vm.GetChildrenFromItemAsync();

            Assert.Equal(AppPage.VideoPlayer, nav.LastPage);
            MediaWrapper wrapper = Assert.IsType<MediaWrapper>(nav.LastParameter);
            Assert.Equal("drive-b", wrapper.DriveId);
            Assert.Equal("vid-b", wrapper.CachedDriveItem.ItemId);
        }
    }

    [Fact]
    public async Task GetChildrenFromItemAsync_DiscardsStaleFolderResponseAfterSwitchingDriveOrFolder()
    {
        TaskCompletionSource<IReadOnlyList<DriveItem>?> folder1Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<DriveItem>?> folder2Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<DriveItem>?> driveBGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-a", "root-a"),
            SharedDrives = [CreateSharedDrive("drive-b", "root-b", "Drive B")],
            ChildrenFactory = (driveId, itemId) => (driveId, itemId) switch
            {
                ("drive-a", "root-a") => Task.FromResult<IReadOnlyList<DriveItem>?>(
                    [CreateFolder("folder-1", "Folder 1"), CreateFolder("folder-2", "Folder 2")]),
                ("drive-a", "folder-1") => folder1Gate.Task,
                ("drive-a", "folder-2") => folder2Gate.Task,
                ("drive-b", "root-b") => driveBGate.Task,
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, MediaSessionState sessionState, FakeNavigationService nav, OneDriveCacheService cacheService) =
            await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            await vm.GetDrivesAsync();
            CachedDrive driveA = vm.DriveList![0];
            CachedDrive driveB = vm.DriveList![1];

            vm.SelectedDriveFolder = driveA;
            await WaitUntilAsync(() => vm.ExplorerItemsList?.Count == 2);

            CachedDriveItem folder1 = vm.ExplorerItemsList![0];
            CachedDriveItem folder2 = vm.ExplorerItemsList![1];

            // Start loading Folder 1 (slow), then open Folder 2 (completes first).
            vm.SelectedExplorerItem = folder1;
            Task folder1Load = vm.GetChildrenFromItemAsync();

            vm.SelectedExplorerItem = folder2;
            Task folder2Load = vm.GetChildrenFromItemAsync();

            folder2Gate.SetResult(CreateMediaPage("vid-f2", "f2.mp4", "folder-2"));
            await folder2Load;
            Assert.Equal("folder-2", vm.ParentItem?.ItemId);
            Assert.Equal("vid-f2", Assert.Single(vm.ExplorerItemsList!).ItemId);

            // Stale Folder 1 completes; Folder 2 must stay active.
            folder1Gate.SetResult(CreateMediaPage("vid-f1", "f1.mp4", "folder-1"));
            await folder1Load;
            Assert.Equal("folder-2", vm.ParentItem?.ItemId);
            Assert.Equal("vid-f2", Assert.Single(vm.ExplorerItemsList!).ItemId);

            // Switch to Drive B while a folder load on Drive A is still in flight.
            TaskCompletionSource<IReadOnlyList<DriveItem>?> folder3Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CachedDriveItem folder3 = new() { ItemId = "folder-3", ParentItemId = "folder-2", Name = "Folder 3", IsFolder = true };
            graph.ChildrenFactory = (driveId, itemId) => (driveId, itemId) switch
            {
                ("drive-a", "folder-3") => folder3Gate.Task,
                ("drive-b", "root-b") => driveBGate.Task,
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            };

            vm.SelectedExplorerItem = folder3;
            Task folder3Load = vm.GetChildrenFromItemAsync();

            vm.SelectedDriveFolder = driveB;
            driveBGate.SetResult(CreateMediaPage("vid-b", "b.mp4", "root-b"));
            await WaitUntilAsync(() => vm.ExplorerItemsList is [{ ItemId: "vid-b" }]);

            // Stale Folder 3 from Drive A completes after Drive B loaded; must be discarded.
            folder3Gate.SetResult(CreateMediaPage("vid-f3", "f3.mp4", "folder-3"));
            await folder3Load;

            Assert.Null(vm.ParentItem);
            CachedDriveItem activeItem = Assert.Single(vm.ExplorerItemsList!);
            Assert.Equal("vid-b", activeItem.ItemId);
            Assert.Equal("vid-b", Assert.Single(sessionState.PlayableMediaItems).ItemId);

            vm.SelectedExplorerItem = activeItem;
            await vm.GetChildrenFromItemAsync();
            MediaWrapper wrapper = Assert.IsType<MediaWrapper>(nav.LastParameter);
            Assert.Equal("drive-b", wrapper.DriveId);
        }
    }

    [Fact]
    public async Task ReloadCommand_RefreshesDrivesAndPreservesOpenFolder_AndFallsBackIfFolderDeleted()
    {
        List<DriveItem> folder1Remote = [CreateVideo("v1", "ep1.mp4")];
        bool deleteFolder1 = false;

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId) => itemId switch
            {
                "root-1" => Task.FromResult<IReadOnlyList<DriveItem>?>(
                    deleteFolder1 ? [CreateVideo("root-vid", "root.mp4")] : [CreateFolder("folder-1", "Season 1")]),
                "folder-1" => deleteFolder1
                    ? Task.FromResult<IReadOnlyList<DriveItem>?>(null)
                    : Task.FromResult<IReadOnlyList<DriveItem>?>(folder1Remote.ToList()),
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, MediaSessionState sessionState, _, OneDriveCacheService cacheService) =
            await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            await vm.EnsureLoadedAsync();
            vm.SelectedDriveFolder = Assert.Single(vm.DriveList!);
            await WaitUntilAsync(() => vm.ExplorerItemsList is [{ ItemId: "folder-1" }]);

            vm.SelectedExplorerItem = vm.ExplorerItemsList![0];
            await vm.GetChildrenFromItemAsync();
            Assert.Equal("folder-1", vm.ParentItem?.ItemId);
            Assert.Equal(["v1"], vm.ExplorerItemsList!.Select(i => i.ItemId).ToArray());

            // Remote folder gains a new episode; Reload must keep Season 1 open and show both episodes.
            folder1Remote.Add(CreateVideo("v2", "ep2.mp4"));
            await vm.ReloadCommand.ExecuteAsync(null);

            Assert.Equal("drive-1", vm.SelectedDriveFolder?.DriveId);
            Assert.Equal("folder-1", vm.ParentItem?.ItemId);
            Assert.Equal(["v1", "v2"], vm.ExplorerItemsList!.Select(i => i.ItemId).ToArray());
            Assert.Equal(2, sessionState.PlayableMediaItems.Count);

            // Now remote Season 1 is deleted; Reload falls back cleanly to the drive root.
            deleteFolder1 = true;
            await vm.ReloadCommand.ExecuteAsync(null);

            Assert.Equal("drive-1", vm.SelectedDriveFolder?.DriveId);
            Assert.Null(vm.ParentItem);
            Assert.Equal(["root-vid"], vm.ExplorerItemsList!.Select(i => i.ItemId).ToArray());
        }
    }

    [Fact]
    public async Task BackgroundFolderRefresh_UpdatesActiveFolderUI_AndIgnoresOtherFolders()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        List<DriveItem> remoteItems = [CreateVideo("v1", "ep1.mp4")];

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId) => itemId switch
            {
                "root-1" => Task.FromResult<IReadOnlyList<DriveItem>?>(remoteItems.ToList()),
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, MediaSessionState sessionState, _, OneDriveCacheService cacheService) =
            await CreateViewModelAsync(graph, staleAfter: TimeSpan.FromMinutes(1), timeProvider: clock);
        using (vm)
        using (cacheService)
        {
            await vm.GetDrivesAsync();
            CachedDrive drive = Assert.Single(vm.DriveList!);

            vm.SelectedDriveFolder = drive;
            await WaitUntilAsync(() => vm.ExplorerItemsList is [{ ItemId: "v1" }]);
            vm.SelectedExplorerItem = vm.ExplorerItemsList![0];

            // Remote folder changes and cache becomes stale; re-querying triggers background refresh + UI update.
            remoteItems.Add(CreateVideo("v2", "ep2.mp4"));
            clock.Advance(TimeSpan.FromMinutes(2));

            await cacheService.GetFolderItemsAsync(drive, "root-1");
            await cacheService.WaitForBackgroundWorkAsync();

            Assert.Equal(["v1", "v2"], vm.ExplorerItemsList!.Select(i => i.ItemId).ToArray());
            Assert.Equal("v1", vm.SelectedExplorerItem?.ItemId);
            Assert.Equal(2, sessionState.PlayableMediaItems.Count);
        }
    }

    [Fact]
    public async Task ToParentFolderAndCacheCleared_NavigateBackCleanly_AndResetLoadedState()
    {
        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId) => itemId switch
            {
                "root-1" => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateFolder("sub-1", "Sub 1")]),
                "sub-1" => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateFolder("sub-2", "Sub 2")]),
                "sub-2" => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("v1", "deep.mp4")]),
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, _, _, OneDriveCacheService cacheService) = await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            await vm.EnsureLoadedAsync();
            vm.SelectedDriveFolder = Assert.Single(vm.DriveList!);
            await WaitUntilAsync(() => vm.ExplorerItemsList is [{ ItemId: "sub-1" }]);

            vm.SelectedExplorerItem = vm.ExplorerItemsList![0];
            await vm.GetChildrenFromItemAsync();
            Assert.Equal("sub-1", vm.ParentItem?.ItemId);

            vm.SelectedExplorerItem = vm.ExplorerItemsList![0];
            await vm.GetChildrenFromItemAsync();
            Assert.Equal("sub-2", vm.ParentItem?.ItemId);
            Assert.Equal("v1", Assert.Single(vm.ExplorerItemsList!).ItemId);

            await vm.ToParentFolderCommand.ExecuteAsync(null);
            Assert.Equal("sub-1", vm.ParentItem?.ItemId);
            Assert.Equal("sub-2", Assert.Single(vm.ExplorerItemsList!).ItemId);

            await vm.ToParentFolderCommand.ExecuteAsync(null);
            Assert.Null(vm.ParentItem);
            Assert.Equal("sub-1", Assert.Single(vm.ExplorerItemsList!).ItemId);

            // Clearing the cache from Settings resets MainPageViewModel so EnsureLoadedAsync reloads cleanly.
            await cacheService.ClearCurrentUserCacheAsync();
            Assert.Null(vm.DriveList);
            Assert.Null(vm.SelectedDriveFolder);
            Assert.Null(vm.ExplorerItemsList);

            await vm.EnsureLoadedAsync();
            Assert.Single(vm.DriveList!);
        }
    }

    [Fact]
    public async Task ReloadCommand_PreservesFolderStackAndParentNavigation_WhenBothFolderAndRootFallbackFail()
    {
        bool failChildren = false;

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId) =>
            {
                if (failChildren)
                {
                    return Task.FromResult<IReadOnlyList<DriveItem>?>(null);
                }

                return itemId switch
                {
                    "root-1" => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateFolder("folder-1", "Season 1")]),
                    "folder-1" => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("v1", "ep1.mp4")]),
                    _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
                };
            }
        };

        (MainPageViewModel vm, _, _, OneDriveCacheService cacheService) = await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            await vm.EnsureLoadedAsync();
            vm.SelectedDriveFolder = Assert.Single(vm.DriveList!);
            await WaitUntilAsync(() => vm.ExplorerItemsList is [{ ItemId: "folder-1" }]);

            vm.SelectedExplorerItem = vm.ExplorerItemsList![0];
            await vm.GetChildrenFromItemAsync();
            Assert.Equal("folder-1", vm.ParentItem?.ItemId);

            // Simulate transient failure for both subfolder and drive root during Reload.
            failChildren = true;
            await vm.ReloadCommand.ExecuteAsync(null);

            Assert.Equal("folder-1", vm.ParentItem?.ItemId);
            Assert.Equal(["v1"], vm.ExplorerItemsList!.Select(i => i.ItemId).ToArray());

            // Parent navigation must still work because the folder stack was preserved.
            failChildren = false;
            await vm.ToParentFolderCommand.ExecuteAsync(null);
            Assert.Null(vm.ParentItem);
            Assert.Equal(["folder-1"], vm.ExplorerItemsList!.Select(i => i.ItemId).ToArray());
        }
    }

    [Fact]
    public async Task GetDrivesAsync_DiscardsStaleResultAfterLogout_AndCacheClearedReloadsWhenPageIsActive()
    {
        TaskCompletionSource<DriveItem?> rootGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool useGate = true;

        FakeGraphService graph = new()
        {
            RootDriveAsyncFactory = () => useGate
                ? rootGate.Task
                : Task.FromResult<DriveItem?>(CreateRootDrive("drive-1", "root-1"))
        };

        (MainPageViewModel vm, _, _, OneDriveCacheService cacheService) = await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            // Start GetDrivesAsync, then log out before it completes; late result must not populate DriveList.
            Task getDrivesTask = vm.GetDrivesAsync();
            await vm.LogoutCommand.ExecuteAsync(null);

            rootGate.SetResult(CreateRootDrive("drive-stale", "root-stale"));
            await getDrivesTask;
            Assert.Null(vm.DriveList);

            // When MainPage is active and CacheCleared fires, it must reload instead of staying blank.
            useGate = false;
            await cacheService.InitializeAsync();
            vm.SetPageActive(true);
            await vm.EnsureLoadedAsync();
            Assert.Single(vm.DriveList!);

            await cacheService.ClearCurrentUserCacheAsync();
            await WaitUntilAsync(() => vm.DriveList is [{ DriveId: "drive-1" }]);
        }
    }

    [Fact]
    public async Task LoadUserInformationAsync_FallsBackToDisplayName_AndHandlesMissingPhoto()
    {
        FakeGraphService graph = new()
        {
            CurrentUser = new User { DisplayName = "Alex Example" },
            OwnerPhotoStream = null
        };

        (MainPageViewModel vm, _, _, OneDriveCacheService cacheService) = await CreateViewModelAsync(graph);
        using (vm)
        using (cacheService)
        {
            await vm.LoadUserInformationAsync();

            Assert.Equal("Hi, Alex Example", vm.CurrentUsername);
            Assert.Null(vm.ProfileImageBytes);
        }
    }

    private async Task<(MainPageViewModel ViewModel, MediaSessionState SessionState, FakeNavigationService Nav, OneDriveCacheService Cache)> CreateViewModelAsync(
        FakeGraphService graph,
        TimeSpan? staleAfter = null,
        TimeProvider? timeProvider = null)
    {
        FakeAuthService auth = new();
        OneDriveCacheService cache = new(
            graph,
            auth,
            new JsonUserCacheStore(_tempDir),
            new OneDriveCacheOptions { StaleAfter = staleAfter ?? TimeSpan.FromMinutes(5) },
            timeProvider);
        await cache.InitializeAsync();

        MediaSessionState sessionState = new();
        FakeNavigationService nav = new();
        MainPageViewModel vm = new(graph, auth, cache, sessionState, nav, new ImmediateDispatcher());
        return (vm, sessionState, nav, cache);
    }

    private static DriveItem CreateRootDrive(string driveId, string rootId)
    {
        return new DriveItem
        {
            Id = rootId,
            Folder = new Folder { ChildCount = 2 },
            ParentReference = new ItemReference { DriveId = driveId }
        };
    }

    private static DriveItem CreateSharedDrive(string driveId, string rootId, string name)
    {
        return new DriveItem
        {
            Id = rootId,
            Name = name,
            Folder = new Folder { ChildCount = 2 },
            RemoteItem = new RemoteItem { ParentReference = new ItemReference { DriveId = driveId } }
        };
    }

    private static DriveItem CreateFolder(string itemId, string name)
    {
        return new DriveItem
        {
            Id = itemId,
            Name = name,
            Folder = new Folder { ChildCount = 1 }
        };
    }

    private static DriveItem CreateVideo(string itemId, string name)
    {
        return new DriveItem
        {
            Id = itemId,
            Name = name,
            Size = 1024,
            File = new FileObject { MimeType = "video/mp4" }
        };
    }

    private static IReadOnlyList<DriveItem> CreateMediaPage(string itemId, string name, string parentId)
    {
        return
        [
            new DriveItem
            {
                Id = itemId,
                Name = name,
                Size = 1024,
                File = new FileObject { MimeType = "video/mp4" },
                ParentReference = new ItemReference { Id = parentId }
            }
        ];
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        Assert.True(predicate(), "Timed out waiting for async ViewModel update.");
    }

    public void Dispose()
    {
        if (System.IO.Directory.Exists(_tempDir))
        {
            System.IO.Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = startUtc;

        public override DateTimeOffset GetUtcNow()
        {
            return _utcNow;
        }

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }

    private sealed class ImmediateDispatcher : IUiDispatcher
    {
        public void Enqueue(Action action)
        {
            action();
        }

        public Task EnqueueAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public Task<T> EnqueueAsync<T>(Func<Task<T>> asyncAction)
        {
            return asyncAction();
        }
    }

    private sealed class FakeNavigationService : INavigationService
    {
        public AppPage? LastPage { get; private set; }
        public object? LastParameter { get; private set; }
        public bool CanGoBack => false;

        public bool GoBack()
        {
            return false;
        }

        public bool Navigate(AppPage page, object? parameter = null)
        {
            LastPage = page;
            LastParameter = parameter;
            return true;
        }
    }

    private sealed class FakeAuthService : IGraphAuthService
    {
        public long CurrentSessionId => 1;

        public Task InitializeAsync()
        {
            return Task.CompletedTask;
        }

        public Task<bool> IsLoggedInAsync()
        {
            return Task.FromResult(true);
        }

        public Task<string?> GetAccessTokenAsync()
        {
            return Task.FromResult<string?>("fake-token");
        }

        public Task<AuthTokenResult?> GetAccessTokenWithSessionAsync()
        {
            return Task.FromResult<AuthTokenResult?>(new AuthTokenResult("fake-token", "user-123", CurrentSessionId));
        }

        public Task<string?> AcquireTokenInteractiveAsync()
        {
            return Task.FromResult<string?>("fake-token");
        }

        public Task<string?> GetCurrentUserIdAsync()
        {
            return Task.FromResult<string?>("user-123");
        }

        public Task SignOutAsync()
        {
            return Task.CompletedTask;
        }
    }

    private sealed class FakeGraphService : IGraphService
    {
        public User? CurrentUser { get; set; }
        public Stream? OwnerPhotoStream { get; set; }
        public DriveItem? RootDrive { get; set; } = CreateRootDrive("drive-1", "root-1");
        public Func<Task<DriveItem?>>? RootDriveAsyncFactory { get; set; }
        public IReadOnlyList<DriveItem> SharedDrives { get; set; } = Array.Empty<DriveItem>();
        public Func<string, string, Task<IReadOnlyList<DriveItem>?>>? ChildrenFactory { get; set; }

        public Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(CurrentUser);
        }

        public Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(string driveId, string itemId, CancellationToken cancellationToken = default)
        {
            if (ChildrenFactory is not null)
                return ChildrenFactory(driveId, itemId);

            return Task.FromResult<IReadOnlyList<DriveItem>?>(null);
        }

        public Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default)
        {
            if (RootDriveAsyncFactory is not null)
                return RootDriveAsyncFactory();

            return Task.FromResult(RootDrive);
        }

        public Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(SharedDrives);
        }

        public Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(OwnerPhotoStream);
        }

        public Task<DriveItem?> GetItemInformationAsync(string driveId, string itemId, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }
    }
}
