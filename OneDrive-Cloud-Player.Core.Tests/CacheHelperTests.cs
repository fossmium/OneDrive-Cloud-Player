using Microsoft.Graph;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.Services;

namespace OneDrive_Cloud_Player.Core.Tests;

public class CacheHelperTests : IDisposable
{
    private readonly string _tempDir;

    public CacheHelperTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ocp-cache-tests-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ConvertGraphItem_AcceptsFoldersMediaAndMkv_RejectsOtherFiles()
    {
        CacheHelper helper = CreateCacheHelper();

        DriveItem folder = new() { Id = "f1", Name = "Movies", Folder = new Folder { ChildCount = 3 } };
        DriveItem mp4 = new() { Id = "v1", Name = "clip.mp4", Size = 2048, File = new Microsoft.Graph.File { MimeType = "video/mp4" } };
        DriveItem mkv = new() { Id = "v2", Name = "anime.mkv", Size = 4096, File = new Microsoft.Graph.File { MimeType = "application/octet-stream" } };
        DriveItem txt = new() { Id = "t1", Name = "notes.txt", Size = 128, File = new Microsoft.Graph.File { MimeType = "text/plain" } };

        CachedDriveItem? folderResult = helper.ConvertGraphItem(folder);
        CachedDriveItem? mp4Result = helper.ConvertGraphItem(mp4);
        CachedDriveItem? mkvResult = helper.ConvertGraphItem(mkv);
        CachedDriveItem? txtResult = helper.ConvertGraphItem(txt);

        Assert.NotNull(folderResult);
        Assert.True(folderResult.IsFolder);
        Assert.Equal(3, folderResult.ChildCount);

        Assert.NotNull(mp4Result);
        Assert.False(mp4Result.IsFolder);
        Assert.Equal("video/mp4", mp4Result.MimeType);

        Assert.NotNull(mkvResult);
        Assert.Equal("anime.mkv", mkvResult.Name);

        Assert.Null(txtResult);
    }

    [Fact]
    public async Task UpdateDriveCacheAsync_PreservesExistingDriveItems()
    {
        FakeGraphService graph = new()
        {
            RootDrive = new DriveItem
            {
                Id = "root-id",
                Folder = new Folder { ChildCount = 2 },
                ParentReference = new ItemReference { DriveId = "drive-1" }
            }
        };
        CacheHelper helper = CreateCacheHelper(graph);
        await helper.InitializeAsync(hasAlreadyLoggedIn: false);

        CachedDrive existing = new()
        {
            DriveId = "drive-1",
            Id = "root-id",
            DriveName = "Your Drive",
            ItemList =
            [
                new CachedDriveItem { ItemId = "item-1", ParentItemId = "root-id", Name = "ep1.mkv" }
            ]
        };
        helper.CurrentUserCache!.Drives.Add(existing);

        await helper.UpdateDriveCacheAsync();

        CachedDrive refreshed = Assert.Single(helper.CurrentUserCache.Drives);
        CachedDriveItem preserved = Assert.Single(refreshed.ItemList);
        Assert.Equal("item-1", preserved.ItemId);
    }

    [Fact]
    public async Task WriteAndReadGraphCache_RoundTripsAcrossInstances()
    {
        CacheHelper writer = CreateCacheHelper();
        await writer.InitializeAsync(hasAlreadyLoggedIn: false);
        writer.CurrentUserCache!.Drives.Add(new CachedDrive
        {
            DriveId = "d1",
            Id = "root",
            DriveName = "Your Drive",
            ItemList =
            [
                new CachedDriveItem { ItemId = "m1", ParentItemId = "root", Name = "movie.mp4", Size = 1000 }
            ]
        });

        await writer.WriteGraphCacheAsync();

        CacheHelper reader = CreateCacheHelper();
        await reader.InitializeAsync(hasAlreadyLoggedIn: false);

        Assert.NotNull(reader.CurrentUserCache);
        CachedDrive loadedDrive = Assert.Single(reader.CurrentUserCache.Drives);
        Assert.Equal("Your Drive", loadedDrive.DriveName);
        Assert.Equal("movie.mp4", Assert.Single(loadedDrive.ItemList).Name);
    }

    [Fact]
    public void MediaSessionState_FiltersFoldersOut()
    {
        MediaSessionState sessionState = new();
        sessionState.SetCurrentFolderItems(
        [
            new CachedDriveItem { ItemId = "f1", Name = "Subfolder", IsFolder = true },
            new CachedDriveItem { ItemId = "m1", Name = "ep1.mkv", IsFolder = false },
            new CachedDriveItem { ItemId = "m2", Name = "ep2.mkv", IsFolder = false }
        ]);

        Assert.Equal(2, sessionState.PlayableMediaItems.Count);
        Assert.All(sessionState.PlayableMediaItems, item => Assert.False(item.IsFolder));
    }

    [Fact]
    public async Task GetCachedChildrenFromDriveAsync_UpdatesLiveDriveAfterConcurrentRefresh_AndReturnsSeparateList()
    {
        TaskCompletionSource<IDriveItemChildrenCollectionPage?> childrenFetchGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeGraphService graph = new()
        {
            RootDrive = new DriveItem
            {
                Id = "root-id",
                Folder = new Folder { ChildCount = 1 },
                ParentReference = new ItemReference { DriveId = "drive-1" }
            },
            ChildrenFactory = (_, _) => childrenFetchGate.Task
        };

        CacheHelper helper = CreateCacheHelper(graph);
        await helper.InitializeAsync(hasAlreadyLoggedIn: false);
        helper.CurrentUserCache!.Drives.Add(new CachedDrive
        {
            DriveId = "drive-1",
            Id = "root-id",
            DriveName = "Your Drive"
        });

        Task<List<CachedDriveItem>?> fetchTask = helper.GetCachedChildrenFromDriveAsync("drive-1", "root-id");

        // Replace the cached CachedDrive instance while children fetch is in flight.
        await helper.UpdateDriveCacheAsync();

        DriveItemChildrenCollectionPage page = new();
        page.Add(new DriveItem
        {
            Id = "vid-1",
            Name = "clip.mp4",
            Size = 512,
            File = new Microsoft.Graph.File { MimeType = "video/mp4" }
        });
        childrenFetchGate.SetResult(page);

        List<CachedDriveItem>? returned = await fetchTask;
        Assert.NotNull(returned);
        Assert.Single(returned);

        CachedDrive liveDrive = Assert.Single(helper.CurrentUserCache.Drives);
        Assert.Single(liveDrive.ItemList);
        Assert.Equal("vid-1", liveDrive.ItemList[0].ItemId);
        Assert.NotSame(liveDrive.ItemList, returned);
    }

    [Fact]
    public async Task UpdateChildrenCache_PreservesCachedChildrenWhenGraphFails()
    {
        FakeGraphService graph = new()
        {
            ChildrenFactory = (_, _) => Task.FromResult<IDriveItemChildrenCollectionPage?>(null)
        };
        CacheHelper helper = CreateCacheHelper(graph);
        await helper.InitializeAsync(hasAlreadyLoggedIn: false);

        CachedDrive drive = new()
        {
            DriveId = "drive-1",
            Id = "root-id",
            DriveName = "Your Drive",
            ItemList =
            [
                new CachedDriveItem { ItemId = "folder-1", ParentItemId = "root-id", Name = "Folder", IsFolder = true },
                new CachedDriveItem { ItemId = "vid-1", ParentItemId = "folder-1", Name = "ep1.mkv", IsFolder = false }
            ]
        };
        helper.CurrentUserCache!.Drives.Add(drive);

        bool driveUpdated = await helper.UpdateDriveChildrenCacheAsync("drive-1", "root-id");
        bool itemUpdated = await helper.UpdateItemChildrenCacheAsync("drive-1", "root-id", "folder-1");

        Assert.False(driveUpdated);
        Assert.False(itemUpdated);
        Assert.Equal(2, drive.ItemList.Count);
    }

    [Fact]
    public async Task IsParentChildOfDrive_RequiresSelectedRootId_NotNestedSharedFolderOnSameDrive()
    {
        CacheHelper helper = CreateCacheHelper();
        await helper.InitializeAsync(hasAlreadyLoggedIn: false);

        CachedDrive ancestorRoot = new() { DriveId = "shared-drive", Id = "ancestor-id", DriveName = "Anime" };
        CachedDrive nestedShared = new() { DriveId = "shared-drive", Id = "nested-id", DriveName = "Season 1" };
        helper.CurrentUserCache!.Drives.Add(ancestorRoot);
        helper.CurrentUserCache.Drives.Add(nestedShared);

        Assert.False(helper.IsParentChildOfDrive(ancestorRoot, "nested-id"));
        Assert.True(helper.IsParentChildOfDrive(ancestorRoot, "ancestor-id"));
    }

    [Fact]
    public async Task JsonHandler_ConcurrentWritesFromSeparateInstances_DoNotCollideOnTempFile()
    {
        JsonHandler first = new(_tempDir);
        JsonHandler second = new(_tempDir);

        await Task.WhenAll(
            Enumerable.Range(0, 15).Select(i => first.WriteJsonAsync($"{{\"a\":{i}}}", "graphcache.json"))
                .Concat(Enumerable.Range(0, 15).Select(i => second.WriteJsonAsync($"{{\"b\":{i}}}", "graphcache.json"))));

        Assert.Empty(System.IO.Directory.GetFiles(_tempDir, "*.tmp"));
        string? content = await first.ReadJsonAsync("graphcache.json");
        Assert.NotNull(content);
    }

    [Fact]
    public async Task WriteGraphCacheAsync_SkipsEmptyUninitializedCache_PreservingExistingFile()
    {
        string existingJson = "[{\"userId\":\"user-123\",\"drives\":[{\"driveId\":\"d1\",\"id\":\"root\",\"driveName\":\"Saved Drive\",\"items\":[]}]}]";
        string cacheFile = Path.Combine(_tempDir, "graphcache.json");
        await System.IO.File.WriteAllTextAsync(cacheFile, existingJson);

        CacheHelper uninitializedHelper = CreateCacheHelper();
        Assert.False(uninitializedHelper.HasCacheEntries);

        await uninitializedHelper.WriteGraphCacheAsync();

        string afterFlush = await System.IO.File.ReadAllTextAsync(cacheFile);
        Assert.Equal(existingJson, afterFlush);
    }

    [Fact]
    public async Task ColdCacheLoads_ReturnGraphResultsWhenDiskPersistenceFails()
    {
        // Occupy graphcache.json with a directory so File.Move fails with IOException/UnauthorizedAccessException.
        System.IO.Directory.CreateDirectory(Path.Combine(_tempDir, "graphcache.json"));

        DriveItemChildrenCollectionPage page = new();
        page.Add(new DriveItem
        {
            Id = "vid-1",
            Name = "clip.mp4",
            Size = 512,
            File = new Microsoft.Graph.File { MimeType = "video/mp4" }
        });

        FakeGraphService graph = new()
        {
            RootDrive = new DriveItem
            {
                Id = "root-id",
                Folder = new Folder { ChildCount = 1 },
                ParentReference = new ItemReference { DriveId = "drive-1" }
            },
            ChildrenFactory = (_, _) => Task.FromResult<IDriveItemChildrenCollectionPage?>(page)
        };

        CacheHelper helper = CreateCacheHelper(graph);
        await helper.InitializeAsync(hasAlreadyLoggedIn: true);

        List<CachedDrive> drives = await helper.GetDrivesAsync();
        Assert.Single(drives);

        List<CachedDriveItem>? items = await helper.GetCachedChildrenFromDriveAsync("drive-1", "root-id");
        Assert.NotNull(items);
        Assert.Equal("vid-1", Assert.Single(items).ItemId);
    }

    private CacheHelper CreateCacheHelper(FakeGraphService? graph = null)
        => new(graph ?? new FakeGraphService(), new FakeAuthService(), new JsonHandler(_tempDir));

    public void Dispose()
    {
        if (System.IO.Directory.Exists(_tempDir))
        {
            System.IO.Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FakeAuthService : IGraphAuthService
    {
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<bool> IsLoggedInAsync() => Task.FromResult(true);
        public Task<string?> GetAccessTokenAsync() => Task.FromResult<string?>("fake-token");
        public Task<string?> AcquireTokenInteractiveAsync() => Task.FromResult<string?>("fake-token");
        public Task<string?> GetCurrentUserIdAsync() => Task.FromResult<string?>("user-123");
        public Task SignOutAsync() => Task.CompletedTask;
    }

    private sealed class FakeGraphService : IGraphService
    {
        public DriveItem RootDrive { get; set; } = new()
        {
            Id = "root-id",
            Folder = new Folder { ChildCount = 0 },
            ParentReference = new ItemReference { DriveId = "drive-1" }
        };

        public Func<string, string, Task<IDriveItemChildrenCollectionPage?>>? ChildrenFactory { get; set; }

        public Task<Drive> GetDriveInformationAsync(string driveId) => throw new NotImplementedException();
        public Task<User> GetOneDriveUserInformationAsync() => throw new NotImplementedException();
        public Task<IDriveItemChildrenCollectionPage?> GetChildrenOfItemAsync(string driveId, string itemId)
            => ChildrenFactory is not null
                ? ChildrenFactory(driveId, itemId)
                : Task.FromResult<IDriveItemChildrenCollectionPage?>(null);
        public Task<DriveItem> GetUserRootDriveAsync() => Task.FromResult(RootDrive);
        public Task<IDriveSharedWithMeCollectionPage> GetSharedDrivesAsync() => Task.FromResult<IDriveSharedWithMeCollectionPage>(new DriveSharedWithMeCollectionPage());
        public Task<Stream> GetOneDriveOwnerPhotoAsync() => throw new NotImplementedException();
        public Task<DriveItem> GetItemInformationAsync(string driveId, string itemId) => throw new NotImplementedException();
    }
}
