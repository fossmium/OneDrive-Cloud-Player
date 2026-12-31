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

        public Task<Drive> GetDriveInformationAsync(string driveId) => throw new NotImplementedException();
        public Task<User> GetOneDriveUserInformationAsync() => throw new NotImplementedException();
        public Task<IDriveItemChildrenCollectionPage?> GetChildrenOfItemAsync(string driveId, string itemId) => Task.FromResult<IDriveItemChildrenCollectionPage?>(null);
        public Task<DriveItem> GetUserRootDriveAsync() => Task.FromResult(RootDrive);
        public Task<IDriveSharedWithMeCollectionPage> GetSharedDrivesAsync() => Task.FromResult<IDriveSharedWithMeCollectionPage>(new DriveSharedWithMeCollectionPage());
        public Task<Stream> GetOneDriveOwnerPhotoAsync() => throw new NotImplementedException();
        public Task<DriveItem> GetItemInformationAsync(string driveId, string itemId) => throw new NotImplementedException();
    }
}
