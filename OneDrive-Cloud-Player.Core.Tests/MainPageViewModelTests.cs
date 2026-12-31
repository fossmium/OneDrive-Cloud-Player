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
            ChildrenFactory = (driveId, _) => driveId switch
            {
                "drive-a" => driveAGate.Task,
                "drive-b" => driveBGate.Task,
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, MediaSessionState sessionState, FakeNavigationService nav, CacheHelper cacheHelper) = await CreateViewModelAsync(graph);

        CachedDrive driveA = new() { DriveId = "drive-a", Id = "root-a", DriveName = "Drive A" };
        CachedDrive driveB = new() { DriveId = "drive-b", Id = "root-b", DriveName = "Drive B" };
        cacheHelper.CurrentUserCache!.Drives.Add(driveA);
        cacheHelper.CurrentUserCache.Drives.Add(driveB);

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

    [Fact]
    public async Task GetChildrenFromItemAsync_DiscardsStaleFolderResponseAfterSwitchingDriveOrFolder()
    {
        TaskCompletionSource<IReadOnlyList<DriveItem>?> folder1Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<DriveItem>?> folder2Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<DriveItem>?> driveBGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        FakeGraphService graph = new()
        {
            ChildrenFactory = (driveId, itemId) => (driveId, itemId) switch
            {
                ("drive-a", "folder-1") => folder1Gate.Task,
                ("drive-a", "folder-2") => folder2Gate.Task,
                ("drive-b", "root-b") => driveBGate.Task,
                _ => Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>())
            }
        };

        (MainPageViewModel vm, MediaSessionState sessionState, FakeNavigationService nav, CacheHelper cacheHelper) = await CreateViewModelAsync(graph);

        CachedDriveItem folder1 = new() { ItemId = "folder-1", ParentItemId = "root-a", Name = "Folder 1", IsFolder = true };
        CachedDriveItem folder2 = new() { ItemId = "folder-2", ParentItemId = "root-a", Name = "Folder 2", IsFolder = true };
        CachedDrive driveA = new()
        {
            DriveId = "drive-a",
            Id = "root-a",
            DriveName = "Drive A",
            ItemList = [folder1, folder2]
        };
        CachedDrive driveB = new() { DriveId = "drive-b", Id = "root-b", DriveName = "Drive B" };
        cacheHelper.CurrentUserCache!.Drives.Add(driveA);
        cacheHelper.CurrentUserCache.Drives.Add(driveB);

        vm.SelectedDriveFolder = driveA;
        await WaitUntilAsync(() => vm.ExplorerItemsList?.Count == 2);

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

        // Now test switching to Drive B while a folder load on Drive A is still in flight.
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

    [Fact]
    public async Task LoadUserInformationAsync_FallsBackToDisplayName_AndHandlesMissingPhoto()
    {
        FakeGraphService graph = new()
        {
            CurrentUser = new User { DisplayName = "Alex Example" },
            OwnerPhotoStream = null
        };

        (MainPageViewModel vm, _, _, _) = await CreateViewModelAsync(graph);
        await vm.LoadUserInformationAsync();

        Assert.Equal("Hi, Alex Example", vm.CurrentUsername);
        Assert.Null(vm.ProfileImageBytes);
    }

    private async Task<(MainPageViewModel ViewModel, MediaSessionState SessionState, FakeNavigationService Nav, CacheHelper Cache)> CreateViewModelAsync(FakeGraphService graph)
    {
        FakeAuthService auth = new();
        CacheHelper cache = new(graph, auth, new JsonHandler(_tempDir));
        await cache.InitializeAsync(hasAlreadyLoggedIn: false);

        MediaSessionState sessionState = new();
        FakeNavigationService nav = new();
        MainPageViewModel vm = new(graph, auth, cache, sessionState, nav, new ImmediateDispatcher());
        return (vm, sessionState, nav, cache);
    }

    private static IReadOnlyList<DriveItem> CreateMediaPage(string itemId, string name, string parentId)
        =>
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

    private sealed class FakeNavigationService : INavigationService
    {
        public AppPage? LastPage { get; private set; }
        public object? LastParameter { get; private set; }
        public bool CanGoBack => false;
        public bool GoBack() => false;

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
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<bool> IsLoggedInAsync() => Task.FromResult(true);
        public Task<string?> GetAccessTokenAsync() => Task.FromResult<string?>("fake-token");
        public Task<AuthTokenResult?> GetAccessTokenWithSessionAsync() => Task.FromResult<AuthTokenResult?>(new AuthTokenResult("fake-token", "user-123", CurrentSessionId));
        public Task<string?> AcquireTokenInteractiveAsync() => Task.FromResult<string?>("fake-token");
        public Task<string?> GetCurrentUserIdAsync() => Task.FromResult<string?>("user-123");
        public Task SignOutAsync() => Task.CompletedTask;
    }

    private sealed class FakeGraphService : IGraphService
    {
        public User? CurrentUser { get; set; }
        public Stream? OwnerPhotoStream { get; set; }
        public Func<string, string, Task<IReadOnlyList<DriveItem>?>>? ChildrenFactory { get; set; }

        public Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentUser);
        public Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(string driveId, string itemId, CancellationToken cancellationToken = default)
            => ChildrenFactory is not null
                ? ChildrenFactory(driveId, itemId)
                : Task.FromResult<IReadOnlyList<DriveItem>?>(null);
        public Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default) => Task.FromResult(OwnerPhotoStream);
        public Task<DriveItem?> GetItemInformationAsync(string driveId, string itemId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
