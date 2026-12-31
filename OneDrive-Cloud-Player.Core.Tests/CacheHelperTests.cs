using Microsoft.Graph.Models;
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
        DriveItem mp4 = new() { Id = "v1", Name = "clip.mp4", Size = 2048, File = new FileObject { MimeType = "video/mp4" } };
        DriveItem mkv = new() { Id = "v2", Name = "anime.mkv", Size = 4096, File = new FileObject { MimeType = "application/octet-stream" } };
        DriveItem txt = new() { Id = "t1", Name = "notes.txt", Size = 128, File = new FileObject { MimeType = "text/plain" } };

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
        TaskCompletionSource<IReadOnlyList<DriveItem>?> childrenFetchGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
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

        List<DriveItem> page =
        [
            new DriveItem
            {
                Id = "vid-1",
                Name = "clip.mp4",
                Size = 512,
                File = new FileObject { MimeType = "video/mp4" }
            }
        ];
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
            ChildrenFactory = (_, _) => Task.FromResult<IReadOnlyList<DriveItem>?>(null)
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

        List<DriveItem> page =
        [
            new DriveItem
            {
                Id = "vid-1",
                Name = "clip.mp4",
                Size = 512,
                File = new FileObject { MimeType = "video/mp4" }
            }
        ];

        FakeGraphService graph = new()
        {
            RootDrive = new DriveItem
            {
                Id = "root-id",
                Folder = new Folder { ChildCount = 1 },
                ParentReference = new ItemReference { DriveId = "drive-1" }
            },
            ChildrenFactory = (_, _) => Task.FromResult<IReadOnlyList<DriveItem>?>(page)
        };

        CacheHelper helper = CreateCacheHelper(graph);
        await helper.InitializeAsync(hasAlreadyLoggedIn: true);

        List<CachedDrive> drives = await helper.GetDrivesAsync();
        Assert.Single(drives);

        List<CachedDriveItem>? items = await helper.GetCachedChildrenFromDriveAsync("drive-1", "root-id");
        Assert.NotNull(items);
        Assert.Equal("vid-1", Assert.Single(items).ItemId);
    }

    [Fact]
    public async Task SeparateInstances_MergeChangedFoldersAndUsersWithoutOverwritingEachOther()
    {
        // Seed initial graphcache.json with User 1 having Drive 1 and Folder A cached.
        CacheHelper seed = CreateCacheHelper(userId: "user-1");
        await seed.InitializeAsync(hasAlreadyLoggedIn: false);
        seed.CurrentUserCache!.Drives.Add(new CachedDrive
        {
            DriveId = "drive-1",
            Id = "root-1",
            DriveName = "Your Drive",
            ItemList =
            [
                new CachedDriveItem { ItemId = "folder-a", ParentItemId = "root-1", Name = "Folder A", IsFolder = true },
                new CachedDriveItem { ItemId = "folder-b", ParentItemId = "root-1", Name = "Folder B", IsFolder = true },
                new CachedDriveItem { ItemId = "vid-a", ParentItemId = "folder-a", Name = "a.mp4", IsFolder = false }
            ]
        });
        await seed.WriteGraphCacheAsync();

        // Instance A (User 1) and Instance B (User 1) load the same initial snapshot.
        FakeGraphService graphA = new()
        {
            RootDrive = new DriveItem
            {
                Id = "root-1",
                Folder = new Folder { ChildCount = 2 },
                ParentReference = new ItemReference { DriveId = "drive-1" }
            },
            ChildrenFactory = (_, itemId) =>
            {
                List<DriveItem> page = new();
                if (itemId == "folder-a")
                {
                    page.Add(new DriveItem
                    {
                        Id = "vid-a2",
                        Name = "a2.mp4",
                        Size = 100,
                        File = new FileObject { MimeType = "video/mp4" },
                        ParentReference = new ItemReference { Id = "folder-a" }
                    });
                }

                return Task.FromResult<IReadOnlyList<DriveItem>?>(page);
            }
        };
        FakeGraphService graphB = new()
        {
            ChildrenFactory = (_, itemId) =>
            {
                List<DriveItem> page = new();
                if (itemId == "folder-b")
                {
                    page.Add(new DriveItem
                    {
                        Id = "vid-b1",
                        Name = "b1.mp4",
                        Size = 200,
                        File = new FileObject { MimeType = "video/mp4" },
                        ParentReference = new ItemReference { Id = "folder-b" }
                    });
                }

                return Task.FromResult<IReadOnlyList<DriveItem>?>(page);
            }
        };
        FakeGraphService graphUser2 = new()
        {
            RootDrive = new DriveItem
            {
                Id = "root-2",
                Folder = new Folder { ChildCount = 1 },
                ParentReference = new ItemReference { DriveId = "drive-2" }
            }
        };

        CacheHelper instanceA = CreateCacheHelper(graphA, userId: "user-1");
        CacheHelper instanceB = CreateCacheHelper(graphB, userId: "user-1");
        CacheHelper instanceUser2 = CreateCacheHelper(graphUser2, userId: "user-2");

        await instanceA.InitializeAsync(hasAlreadyLoggedIn: false);
        await instanceB.InitializeAsync(hasAlreadyLoggedIn: false);
        await instanceUser2.InitializeAsync(hasAlreadyLoggedIn: false);

        // Instance B caches Folder B and persists.
        CachedDrive driveInB = Assert.Single(instanceB.CurrentUserCache!.Drives);
        List<CachedDriveItem>? folderBItems = await instanceB.GetCachedChildrenFromItemAsync(driveInB, "folder-b");
        Assert.NotNull(folderBItems);
        Assert.Equal("vid-b1", Assert.Single(folderBItems).ItemId);

        // Instance for User 2 fetches its drives and persists.
        List<CachedDrive> user2Drives = await instanceUser2.GetDrivesAsync();
        Assert.Single(user2Drives);

        // Instance A (still holding its older startup snapshot) updates Folder A and refreshes User 1's drive list.
        Assert.True(await instanceA.UpdateItemChildrenCacheAsync("drive-1", "root-1", "folder-a"));
        await instanceA.UpdateDriveCacheAsync();
        await instanceA.WriteGraphCacheAsync();

        // Instance B closes with no pending dirty changes; its close flush must not clobber A or User 2.
        await instanceB.WriteGraphCacheAsync();

        // Verify disk contains BOTH User 1 (with both updated Folder A and Instance B's Folder B) AND User 2.
        CacheHelper verifier = CreateCacheHelper(userId: "user-1");
        await verifier.InitializeAsync(hasAlreadyLoggedIn: false);

        Assert.Equal(2, verifier.Cache.Count);
        OneDriveCache? savedUser1 = verifier.Cache.FirstOrDefault(u => u.UserId == "user-1");
        OneDriveCache? savedUser2 = verifier.Cache.FirstOrDefault(u => u.UserId == "user-2");
        Assert.NotNull(savedUser1);
        Assert.NotNull(savedUser2);

        CachedDrive savedDrive1 = Assert.Single(savedUser1.Drives);
        Assert.Contains(savedDrive1.ItemList, i => i.ItemId == "vid-a2" && i.ParentItemId == "folder-a");
        Assert.DoesNotContain(savedDrive1.ItemList, i => i.ItemId == "vid-a");
        Assert.Contains(savedDrive1.ItemList, i => i.ItemId == "vid-b1" && i.ParentItemId == "folder-b");

        CachedDrive savedDrive2 = Assert.Single(savedUser2.Drives);
        Assert.Equal("drive-2", savedDrive2.DriveId);
    }

    [Fact]
    public async Task ReadGraphCacheAsync_LoadsLegacyNewtonsoftCacheWithNullableFields()
    {
        const string legacyJson = """
            [
              {
                "userId": "user-123",
                "drives": [
                  {
                    "driveId": "d1",
                    "id": "root-1",
                    "driveName": "Your Drive",
                    "ownerName": null,
                    "isSharedFolder": false,
                    "childrenCount": 2,
                    "items": [
                      {
                        "itemId": "i1",
                        "parentItemId": "root-1",
                        "isFolder": false,
                        "name": "episode.mkv",
                        "size": 123456,
                        "childCount": null,
                        "mimeType": "application/octet-stream"
                      }
                    ]
                  },
                  {
                    "driveId": "d2",
                    "id": "root-2",
                    "driveName": "Shared",
                    "isSharedFolder": true,
                    "items": null
                  }
                ]
              }
            ]
            """;

        await System.IO.File.WriteAllTextAsync(Path.Combine(_tempDir, "graphcache.json"), legacyJson);

        CacheHelper helper = CreateCacheHelper(userId: "user-123");
        await helper.InitializeAsync(hasAlreadyLoggedIn: false);

        Assert.NotNull(helper.CurrentUserCache);
        Assert.Equal(2, helper.CurrentUserCache.Drives.Count);
        Assert.Equal("episode.mkv", Assert.Single(helper.CurrentUserCache.Drives[0].ItemList).Name);
        Assert.Empty(helper.CurrentUserCache.Drives[1].ItemList);
    }

    [Fact]
    public async Task UpdateDriveCacheAsync_PreservesExistingDrives_WhenRootLookupReturnsNull()
    {
        FakeGraphService graph = new()
        {
            RootDrive = null,
            SharedDrives =
            [
                new DriveItem
                {
                    Id = "shared-1",
                    Name = "Shared Folder",
                    Folder = new Folder { ChildCount = 2 },
                    RemoteItem = new RemoteItem
                    {
                        ParentReference = new ItemReference { DriveId = "remote-drive-1" }
                    }
                }
            ]
        };

        CacheHelper helper = CreateCacheHelper(graph);
        await helper.InitializeAsync(hasAlreadyLoggedIn: false);

        CachedDrive personalDrive = new()
        {
            DriveId = "drive-1",
            Id = "root-id",
            DriveName = "Your Drive",
            ItemList =
            [
                new CachedDriveItem { ItemId = "item-1", ParentItemId = "root-id", Name = "ep1.mkv" }
            ]
        };
        helper.CurrentUserCache!.Drives.Add(personalDrive);
        await helper.WriteGraphCacheAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => helper.UpdateDriveCacheAsync());

        // Existing personal drive and its cached items must remain intact in memory and on disk.
        CachedDrive preservedDrive = Assert.Single(helper.CurrentUserCache.Drives);
        Assert.Equal("drive-1", preservedDrive.DriveId);
        Assert.Equal("item-1", Assert.Single(preservedDrive.ItemList).ItemId);

        await helper.WriteGraphCacheAsync();
        CacheHelper verifier = CreateCacheHelper();
        await verifier.InitializeAsync(hasAlreadyLoggedIn: false);
        CachedDrive diskDrive = Assert.Single(verifier.CurrentUserCache!.Drives);
        Assert.Equal("drive-1", diskDrive.DriveId);
        Assert.Equal("item-1", Assert.Single(diskDrive.ItemList).ItemId);
    }

    private CacheHelper CreateCacheHelper(FakeGraphService? graph = null, string userId = "user-123")
        => new(graph ?? new FakeGraphService(), new FakeAuthService(userId), new JsonHandler(_tempDir));

    public void Dispose()
    {
        if (System.IO.Directory.Exists(_tempDir))
        {
            System.IO.Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FakeAuthService(string userId = "user-123") : IGraphAuthService
    {
        public long CurrentSessionId => 1;
        public Task InitializeAsync() => Task.CompletedTask;
        public Task<bool> IsLoggedInAsync() => Task.FromResult(true);
        public Task<string?> GetAccessTokenAsync() => Task.FromResult<string?>("fake-token");
        public Task<AuthTokenResult?> GetAccessTokenWithSessionAsync() => Task.FromResult<AuthTokenResult?>(new AuthTokenResult("fake-token", userId, CurrentSessionId));
        public Task<string?> AcquireTokenInteractiveAsync() => Task.FromResult<string?>("fake-token");
        public Task<string?> GetCurrentUserIdAsync() => Task.FromResult<string?>(userId);
        public Task SignOutAsync() => Task.CompletedTask;
    }

    private sealed class FakeGraphService : IGraphService
    {
        public DriveItem? RootDrive { get; set; } = new()
        {
            Id = "root-id",
            Folder = new Folder { ChildCount = 0 },
            ParentReference = new ItemReference { DriveId = "drive-1" }
        };

        public IReadOnlyList<DriveItem> SharedDrives { get; set; } = Array.Empty<DriveItem>();

        public Func<string, string, Task<IReadOnlyList<DriveItem>?>>? ChildrenFactory { get; set; }

        public Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(string driveId, string itemId, CancellationToken cancellationToken = default)
            => ChildrenFactory is not null
                ? ChildrenFactory(driveId, itemId)
                : Task.FromResult<IReadOnlyList<DriveItem>?>(null);
        public Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default) => Task.FromResult(RootDrive);
        public Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default) => Task.FromResult(SharedDrives);
        public Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<DriveItem?> GetItemInformationAsync(string driveId, string itemId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
