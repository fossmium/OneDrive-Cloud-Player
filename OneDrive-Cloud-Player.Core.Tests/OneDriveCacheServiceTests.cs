using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.Services;

namespace OneDrive_Cloud_Player.Core.Tests;

public class OneDriveCacheServiceTests : IDisposable
{
    private readonly string _tempDir;

    public OneDriveCacheServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ocp-cache-tests-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void GraphItemMapper_MapsFoldersMediaAndMkv_RejectsOtherFiles_AndMapsDrives()
    {
        DriveItem folder = new() { Id = "f1", Name = "Movies", Folder = new Folder { ChildCount = 3 } };
        DriveItem mp4 = new() { Id = "v1", Name = "clip.mp4", Size = 2048, File = new FileObject { MimeType = "video/mp4" } };
        DriveItem mkv = new() { Id = "v2", Name = "anime.mkv", Size = 4096, File = new FileObject { MimeType = "application/octet-stream" } };
        DriveItem txt = new() { Id = "t1", Name = "notes.txt", Size = 128, File = new FileObject { MimeType = "text/plain" } };

        CachedDriveItem? folderResult = GraphItemMapper.MapDriveItem(folder, "root");
        CachedDriveItem? mp4Result = GraphItemMapper.MapDriveItem(mp4, "root");
        CachedDriveItem? mkvResult = GraphItemMapper.MapDriveItem(mkv, "root");
        CachedDriveItem? txtResult = GraphItemMapper.MapDriveItem(txt, "root");

        Assert.NotNull(folderResult);
        Assert.True(folderResult.IsFolder);
        Assert.Equal("root", folderResult.ParentItemId);
        Assert.Equal(3, folderResult.ChildCount);

        Assert.NotNull(mp4Result);
        Assert.False(mp4Result.IsFolder);
        Assert.Equal("video/mp4", mp4Result.MimeType);

        Assert.NotNull(mkvResult);
        Assert.Equal("anime.mkv", mkvResult.Name);

        Assert.Null(txtResult);

        CachedDrive personal = GraphItemMapper.MapDrive(new DriveItem
        {
            Id = "root-1",
            Folder = new Folder { ChildCount = 5 },
            ParentReference = new ItemReference { DriveId = "drive-1" }
        });
        Assert.Equal("Your Drive", personal.DriveName);
        Assert.Equal("drive-1", personal.DriveId);
        Assert.False(personal.IsSharedFolder);

        CachedDrive shared = GraphItemMapper.MapDrive(new DriveItem
        {
            Id = "shared-1",
            Name = "Anime",
            Folder = new Folder { ChildCount = 10 },
            RemoteItem = new RemoteItem { ParentReference = new ItemReference { DriveId = "remote-drive" } }
        });
        Assert.Equal("Anime", shared.DriveName);
        Assert.Equal("remote-drive", shared.DriveId);
        Assert.True(shared.IsSharedFolder);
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
    public async Task PerUserFiles_IsolateUsers_RoundTripAcrossInstances_AndIgnoreCorruptOrOldSchema()
    {
        FakeGraphService graphA = new()
        {
            RootDrive = CreateRootDrive("drive-a", "root-a"),
            ChildrenFactory = (_, _, _) => Task.FromResult<IReadOnlyList<DriveItem>?>(
                [CreateVideo("vid-a", "a.mp4")])
        };
        FakeGraphService graphB = new()
        {
            RootDrive = CreateRootDrive("drive-b", "root-b"),
            ChildrenFactory = (_, _, _) => Task.FromResult<IReadOnlyList<DriveItem>?>(
                [CreateVideo("vid-b", "b.mp4")])
        };

        using (OneDriveCacheService writerA = CreateService(graphA, userId: "user-a"))
        using (OneDriveCacheService writerB = CreateService(graphB, userId: "user-b"))
        {
            IReadOnlyList<CachedDrive> drivesA = await writerA.GetDrivesAsync();
            await writerA.GetFolderItemsAsync(Assert.Single(drivesA), "root-a");

            IReadOnlyList<CachedDrive> drivesB = await writerB.GetDrivesAsync();
            await writerB.GetFolderItemsAsync(Assert.Single(drivesB), "root-b");
        }

        string cacheDir = Path.Combine(_tempDir, "cache");
        Assert.Equal(2, System.IO.Directory.GetFiles(cacheDir, "user-*.json").Length);

        // Reload User A with a Graph mock that tracks calls; fresh cache must serve from disk with 0 Graph calls.
        int graphCalls = 0;
        FakeGraphService trackingGraph = new()
        {
            OnRootDriveRequested = () => graphCalls++,
            ChildrenFactory = (_, _, _) =>
            {
                graphCalls++;
                return Task.FromResult<IReadOnlyList<DriveItem>?>(Array.Empty<DriveItem>());
            }
        };

        FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
        using (OneDriveCacheService readerA = CreateService(
            trackingGraph,
            userId: "user-a",
            staleAfter: TimeSpan.FromMinutes(10),
            timeProvider: clock))
        {
            IReadOnlyList<CachedDrive> drivesA = await readerA.GetDrivesAsync();
            CachedDrive driveA = Assert.Single(drivesA);
            Assert.Equal("drive-a", driveA.DriveId);

            IReadOnlyList<CachedDriveItem>? itemsA = await readerA.GetFolderItemsAsync(driveA, "root-a");
            Assert.NotNull(itemsA);
            Assert.Equal("a.mp4", Assert.Single(itemsA).Name);
            Assert.Equal(0, graphCalls);
        }

        // Corrupt or mismatched schema version on disk falls back cleanly to a cold fetch.
        string userAFile = Path.Combine(cacheDir, JsonUserCacheStore.GetCacheFileName("user-a"));
        await System.IO.File.WriteAllTextAsync(userAFile, """{"schemaVersion":1,"userId":"user-a","drives":[]}""");

        JsonUserCacheStore store = new(_tempDir);
        Assert.Null(await store.LoadAsync("user-a"));

        await System.IO.File.WriteAllTextAsync(userAFile, "{ invalid-json");
        Assert.Null(await store.LoadAsync("user-a"));
    }

    [Fact]
    public async Task EmptyFolder_IsCachedAndDoesNotRepeatedlyMissWithinCooldown()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        int childrenCalls = 0;

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId, _) =>
            {
                childrenCalls++;
                if (itemId == "empty-folder")
                {
                    // Folder containing only a non-media file becomes empty after filtering.
                    return Task.FromResult<IReadOnlyList<DriveItem>?>(
                    [
                        new DriveItem
                        {
                            Id = "doc-1",
                            Name = "readme.txt",
                            Size = 10,
                            File = new FileObject { MimeType = "text/plain" }
                        }
                    ]);
                }

                return Task.FromResult<IReadOnlyList<DriveItem>?>(
                    [CreateFolder("empty-folder", "Docs")]);
            }
        };

        using OneDriveCacheService service = CreateService(graph, staleAfter: TimeSpan.FromMinutes(5), timeProvider: clock);
        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());

        IReadOnlyList<CachedDriveItem>? firstRead = await service.GetFolderItemsAsync(drive, "empty-folder");
        Assert.NotNull(firstRead);
        Assert.Empty(firstRead);
        Assert.Equal(1, childrenCalls);

        // Second read inside TTL must be served directly from cache with 0 additional Graph calls.
        clock.Advance(TimeSpan.FromSeconds(30));
        IReadOnlyList<CachedDriveItem>? secondRead = await service.GetFolderItemsAsync(drive, "empty-folder");
        Assert.NotNull(secondRead);
        Assert.Empty(secondRead);
        Assert.Equal(1, childrenCalls);
    }

    [Fact]
    public async Task StaleWhileRevalidate_RefreshesAfterCooldown_AndRaisesEventsOnlyWhenContentsChange()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        List<DriveItem> remoteItems = [CreateVideo("v1", "ep1.mp4")];
        int childrenCalls = 0;

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) =>
            {
                childrenCalls++;
                return Task.FromResult<IReadOnlyList<DriveItem>?>(remoteItems.ToList());
            }
        };

        using OneDriveCacheService service = CreateService(graph, staleAfter: TimeSpan.FromMinutes(1), timeProvider: clock);
        List<FolderRefreshedEventArgs> folderEvents = new();
        service.FolderRefreshed += (_, e) => folderEvents.Add(e);

        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());

        // Cold load: fetches once, returns items directly without raising background refresh event.
        IReadOnlyList<CachedDriveItem>? cold = await service.GetFolderItemsAsync(drive, "root-1");
        Assert.NotNull(cold);
        Assert.Single(cold);
        Assert.Equal(1, childrenCalls);
        Assert.Empty(folderEvents);

        // Within TTL: no background refresh.
        clock.Advance(TimeSpan.FromSeconds(30));
        await service.GetFolderItemsAsync(drive, "root-1");
        await service.WaitForBackgroundWorkAsync();
        Assert.Equal(1, childrenCalls);
        Assert.Empty(folderEvents);

        // Past TTL with unchanged remote data: refreshes timestamp in background but does NOT fire UI event.
        clock.Advance(TimeSpan.FromSeconds(45));
        await service.GetFolderItemsAsync(drive, "root-1");
        await service.WaitForBackgroundWorkAsync();
        Assert.Equal(2, childrenCalls);
        Assert.Empty(folderEvents);

        // Past TTL with changed remote data: returns stale snapshot immediately, refreshes in background, fires event.
        remoteItems.Add(CreateVideo("v2", "ep2.mp4"));
        clock.Advance(TimeSpan.FromMinutes(2));

        IReadOnlyList<CachedDriveItem>? staleReturn = await service.GetFolderItemsAsync(drive, "root-1");
        Assert.NotNull(staleReturn);
        Assert.Single(staleReturn);

        await service.WaitForBackgroundWorkAsync();
        Assert.Equal(3, childrenCalls);
        FolderRefreshedEventArgs evt = Assert.Single(folderEvents);
        Assert.Equal("root-1", evt.FolderItemId);
        Assert.Equal(["v1", "v2"], evt.Items.Select(i => i.ItemId).ToArray());
    }

    [Fact]
    public async Task ConcurrentColdFolderRequests_CoalesceIntoSingleGraphCall_AndIsolateCallerCancellation()
    {
        TaskCompletionSource<IReadOnlyList<DriveItem>?> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int graphCalls = 0;

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) =>
            {
                Interlocked.Increment(ref graphCalls);
                return gate.Task;
            }
        };

        using OneDriveCacheService service = CreateService(graph);
        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());

        using CancellationTokenSource caller1Cts = new();
        Task<IReadOnlyList<CachedDriveItem>?> call1 = service.GetFolderItemsAsync(drive, "root-1", caller1Cts.Token);
        Task<IReadOnlyList<CachedDriveItem>?> call2 = service.GetFolderItemsAsync(drive, "root-1");

        // Canceling caller 1 must not cancel caller 2's shared request.
        caller1Cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call1);

        gate.SetResult([CreateVideo("v1", "ep1.mp4")]);
        IReadOnlyList<CachedDriveItem>? result2 = await call2;
        Assert.NotNull(result2);
        Assert.Equal("v1", Assert.Single(result2).ItemId);
        Assert.Equal(1, graphCalls);
    }

    [Fact]
    public async Task RefreshingParentFolder_PrunesDeletedSubtree_WhilePreservingMovedSubfolder()
    {
        Dictionary<string, List<DriveItem>> tree = new()
        {
            ["root-1"] = [CreateFolder("deleted-dir", "Deleted"), CreateFolder("kept-dir", "Kept"), CreateFolder("moved-dir", "Moved")],
            ["deleted-dir"] = [CreateFolder("grandchild-dir", "Nested")],
            ["grandchild-dir"] = [CreateVideo("orphan-vid", "old.mp4")],
            ["kept-dir"] = [CreateVideo("kept-vid", "kept.mp4")],
            ["moved-dir"] = [CreateVideo("moved-vid", "moved.mp4")]
        };

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId, _) => Task.FromResult<IReadOnlyList<DriveItem>?>(tree[itemId].ToList())
        };

        using OneDriveCacheService service = CreateService(graph);
        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());

        // Populate all folders into cache.
        await service.GetFolderItemsAsync(drive, "root-1");
        await service.GetFolderItemsAsync(drive, "deleted-dir");
        await service.GetFolderItemsAsync(drive, "grandchild-dir");
        await service.GetFolderItemsAsync(drive, "kept-dir");
        await service.GetFolderItemsAsync(drive, "moved-dir");

        // Move moved-dir under kept-dir, and delete deleted-dir from root-1.
        tree["kept-dir"] = [CreateVideo("kept-vid", "kept.mp4"), CreateFolder("moved-dir", "Moved")];
        tree["root-1"] = [CreateFolder("kept-dir", "Kept")];

        await service.RefreshFolderItemsAsync(drive, "kept-dir");
        await service.RefreshFolderItemsAsync(drive, "root-1");

        // Verify persisted disk state pruned deleted-dir + grandchild-dir, but kept kept-dir + moved-dir.
        JsonUserCacheStore store = new(_tempDir);
        UserDriveCache? saved = await store.LoadAsync("user-123");
        Assert.NotNull(saved);
        CachedDriveData savedDrive = Assert.Single(saved.Drives);

        Assert.Contains("root-1", savedDrive.Folders.Keys);
        Assert.Contains("kept-dir", savedDrive.Folders.Keys);
        Assert.Contains("moved-dir", savedDrive.Folders.Keys);
        Assert.DoesNotContain("deleted-dir", savedDrive.Folders.Keys);
        Assert.DoesNotContain("grandchild-dir", savedDrive.Folders.Keys);
    }

    [Fact]
    public async Task RefreshFailures_PreserveExistingDrivesAndCachedFolders()
    {
        bool failRoot = false;
        bool failChildren = false;

        FakeGraphService graph = new()
        {
            RootDriveFactory = () => failRoot ? null : CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) => failChildren
                ? Task.FromResult<IReadOnlyList<DriveItem>?>(null)
                : Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("v1", "ep1.mkv")])
        };

        using OneDriveCacheService service = CreateService(graph);
        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());
        Assert.Single((await service.GetFolderItemsAsync(drive, "root-1"))!);

        // Missing root drive must throw and preserve existing drive + cached folders.
        failRoot = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RefreshDrivesAsync());

        // Failing folder refresh must return null and preserve existing cached folder items.
        failRoot = false;
        failChildren = true;
        Assert.Null(await service.RefreshFolderItemsAsync(drive, "root-1"));

        // Cached folder still serves its preserved items within TTL.
        IReadOnlyList<CachedDriveItem>? preserved = await service.GetFolderItemsAsync(drive, "root-1");
        Assert.NotNull(preserved);
        Assert.Equal("v1", Assert.Single(preserved).ItemId);

        // Retrying after a synchronous failure must not replay a poisoned in-flight task.
        failChildren = false;
        IReadOnlyList<CachedDriveItem>? retriedDrives = await service.RefreshFolderItemsAsync(drive, "root-1");
        Assert.NotNull(retriedDrives);
        Assert.Equal("v1", Assert.Single(retriedDrives).ItemId);

        IReadOnlyList<CachedDrive> refreshedDrives = await service.RefreshDrivesAsync();
        Assert.Single(refreshedDrives);
    }

    [Fact]
    public async Task ResetSession_CancelsInFlightFetchesWithoutLeakingOperationCanceledExceptionToCallers()
    {
        TaskCompletionSource folderStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource driveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool gateDrives = false;

        FakeGraphService graph = new()
        {
            RootDriveAsyncFactory = async ct =>
            {
                if (!gateDrives)
                {
                    return CreateRootDrive("drive-1", "root-1");
                }

                driveStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return CreateRootDrive("drive-1", "root-1");
            },
            ChildrenFactory = async (_, _, ct) =>
            {
                folderStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return [CreateVideo("v1", "ep1.mp4")];
            }
        };

        using OneDriveCacheService service = CreateService(graph);
        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());

        // Cancel session while a foreground folder fetch is awaiting Graph.
        Task<IReadOnlyList<CachedDriveItem>?> folderTask = service.GetFolderItemsAsync(drive, "root-1");
        await folderStarted.Task;
        service.ResetSession();
        Assert.Null(await folderTask);

        // Cancel session while a foreground drive refresh is awaiting Graph.
        gateDrives = true;
        Task<IReadOnlyList<CachedDrive>> driveTask = service.RefreshDrivesAsync();
        await driveStarted.Task;
        service.ResetSession();
        Assert.Empty(await driveTask);
    }

    [Fact]
    public async Task ClearCurrentUserCacheAsync_WaitsForInFlightFlush_AndLeavesMemoryAndDiskConsistent()
    {
        TaskCompletionSource firstFlushEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirstFlush = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int writeCount = 0;

        JsonUserCacheStore innerStore = new(_tempDir);
        GatedCacheStore gatedStore = new(
            innerStore,
            onWriteStarting: () =>
            {
                if (Interlocked.Increment(ref writeCount) == 1)
                {
                    firstFlushEntered.TrySetResult();
                    return releaseFirstFlush.Task;
                }

                return Task.CompletedTask;
            });

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("v1", "ep1.mp4")])
        };

        using OneDriveCacheService service = new(
            graph,
            new FakeAuthService("user-123"),
            gatedStore,
            new OneDriveCacheOptions { StaleAfter = TimeSpan.FromMinutes(5) });

        // Start a cold GetDrivesAsync that blocks inside _flushLock during its first write.
        Task<IReadOnlyList<CachedDrive>> initialLoadTask = service.GetDrivesAsync();
        await firstFlushEntered.Task;

        // Start ClearCurrentUserCacheAsync while _flushLock is held, and concurrently trigger a second GetDrivesAsync.
        Task clearTask = service.ClearCurrentUserCacheAsync();
        Task<IReadOnlyList<CachedDrive>> concurrentLoadTask = service.GetDrivesAsync();

        // Release the blocked flush so ClearCurrentUserCacheAsync can acquire _flushLock and finish.
        releaseFirstFlush.SetResult();
        await Task.WhenAll(initialLoadTask, clearTask, concurrentLoadTask);

        // After ClearCurrentUserCacheAsync completes, the disk file must be deleted and memory must be empty
        // (no mismatch where memory has drives while disk was wiped).
        Assert.Null(await innerStore.LoadAsync("user-123"));

        int reloadsAfterClear = 0;
        graph.OnRootDriveRequested = () => reloadsAfterClear++;
        await service.GetDrivesAsync();
        Assert.Equal(1, reloadsAfterClear);
    }

    [Fact]
    public async Task ColdCacheLoads_ReturnGraphResultsWhenDiskWriteFails_AndSeparateInstancesMergeDirtyFolders()
    {
        // 1. Occupy the user cache file path with a directory so disk persistence throws IOException/UnauthorizedAccessException.
        string badDir = Path.Combine(_tempDir, "failing-io");
        string badCacheSubdir = Path.Combine(badDir, "cache");
        System.IO.Directory.CreateDirectory(Path.Combine(badCacheSubdir, JsonUserCacheStore.GetCacheFileName("user-fail")));

        FakeGraphService failIoGraph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("v1", "clip.mp4")])
        };
        using (OneDriveCacheService failIoService = new(
            failIoGraph,
            new FakeAuthService("user-fail"),
            new JsonUserCacheStore(badDir)))
        {
            CachedDrive drive = Assert.Single(await failIoService.GetDrivesAsync());
            IReadOnlyList<CachedDriveItem>? items = await failIoService.GetFolderItemsAsync(drive, "root-1");
            Assert.NotNull(items);
            Assert.Equal("v1", Assert.Single(items).ItemId);
        }

        // 2. Separate instances for the same user refresh different folders and merge cleanly on disk.
        FakeGraphService seedGraph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, itemId, _) => Task.FromResult<IReadOnlyList<DriveItem>?>(itemId switch
            {
                "root-1" => [CreateFolder("folder-a", "A"), CreateFolder("folder-b", "B")],
                "folder-a" => [CreateVideo("old-a", "old-a.mp4")],
                _ => Array.Empty<DriveItem>()
            })
        };

        using (OneDriveCacheService seed = CreateService(seedGraph, userId: "user-merge"))
        {
            CachedDrive drive = Assert.Single(await seed.GetDrivesAsync());
            await seed.GetFolderItemsAsync(drive, "root-1");
            await seed.GetFolderItemsAsync(drive, "folder-a");
        }

        FakeGraphService graphA = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("new-a", "new-a.mp4")])
        };
        FakeGraphService graphB = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, _) => Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("new-b", "new-b.mp4")])
        };

        using (OneDriveCacheService instanceA = CreateService(graphA, userId: "user-merge"))
        using (OneDriveCacheService instanceB = CreateService(graphB, userId: "user-merge"))
        {
            CachedDrive driveA = Assert.Single(await instanceA.GetDrivesAsync());
            CachedDrive driveB = Assert.Single(await instanceB.GetDrivesAsync());

            await instanceB.GetFolderItemsAsync(driveB, "folder-b");
            await instanceA.RefreshFolderItemsAsync(driveA, "folder-a");
            await instanceA.RefreshDrivesAsync();
            await instanceB.FlushAsync();
        }

        JsonUserCacheStore store = new(_tempDir);
        UserDriveCache? merged = await store.LoadAsync("user-merge");
        Assert.NotNull(merged);
        CachedDriveData savedDrive = Assert.Single(merged.Drives);
        Assert.Equal("new-a", Assert.Single(savedDrive.Folders["folder-a"].Items).ItemId);
        Assert.Equal("new-b", Assert.Single(savedDrive.Folders["folder-b"].Items).ItemId);
    }

    [Fact]
    public async Task ClearCurrentUserCacheAsync_DeletesUserAndLegacyFiles_CancelsStaleWork_AndRaisesEvent()
    {
        string legacyCache = Path.Combine(_tempDir, "graphcache.json");
        await System.IO.File.WriteAllTextAsync(legacyCache, "[]");

        TaskCompletionSource<IReadOnlyList<DriveItem>?> bgGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        int fetchCount = 0;

        FakeGraphService graph = new()
        {
            RootDrive = CreateRootDrive("drive-1", "root-1"),
            ChildrenFactory = (_, _, ct) =>
            {
                fetchCount++;
                if (fetchCount == 1)
                {
                    return Task.FromResult<IReadOnlyList<DriveItem>?>([CreateVideo("v1", "ep1.mp4")]);
                }

                return bgGate.Task.WaitAsync(ct);
            }
        };

        using OneDriveCacheService service = CreateService(graph, staleAfter: TimeSpan.FromMinutes(1), timeProvider: clock);
        int clearedEvents = 0;
        int folderEvents = 0;
        service.CacheCleared += (_, _) => clearedEvents++;
        service.FolderRefreshed += (_, _) => folderEvents++;

        CachedDrive drive = Assert.Single(await service.GetDrivesAsync());
        await service.GetFolderItemsAsync(drive, "root-1");

        string userCacheFile = Path.Combine(_tempDir, "cache", JsonUserCacheStore.GetCacheFileName("user-123"));
        Assert.True(System.IO.File.Exists(userCacheFile));

        // Trigger a stale background refresh, then clear the cache before it finishes.
        clock.Advance(TimeSpan.FromMinutes(5));
        await service.GetFolderItemsAsync(drive, "root-1");

        await service.ClearCurrentUserCacheAsync();
        bgGate.TrySetResult([CreateVideo("v2", "stale.mp4")]);
        await service.WaitForBackgroundWorkAsync();

        Assert.Equal(1, clearedEvents);
        Assert.Equal(0, folderEvents);
        Assert.False(System.IO.File.Exists(userCacheFile));
        Assert.False(System.IO.File.Exists(legacyCache));
    }

    [Fact]
    public async Task JsonHandler_ConcurrentWritesFromSeparateInstances_DoNotCollideOnTempFile()
    {
        JsonHandler first = new(_tempDir);
        JsonHandler second = new(_tempDir);

        await Task.WhenAll(
            Enumerable.Range(0, 15).Select(i => first.WriteJsonAsync($"{{\"a\":{i}}}", "test.json"))
                .Concat(Enumerable.Range(0, 15).Select(i => second.WriteJsonAsync($"{{\"b\":{i}}}", "test.json"))));

        Assert.Empty(System.IO.Directory.GetFiles(_tempDir, "*.tmp"));
        Assert.NotNull(await first.ReadJsonAsync("test.json"));
    }

    private OneDriveCacheService CreateService(
        FakeGraphService? graph = null,
        string userId = "user-123",
        TimeSpan? staleAfter = null,
        TimeProvider? timeProvider = null)
    {
        return new OneDriveCacheService(
            graph ?? new FakeGraphService(),
            new FakeAuthService(userId),
            new JsonUserCacheStore(_tempDir),
            new OneDriveCacheOptions { StaleAfter = staleAfter ?? TimeSpan.FromMinutes(5) },
            timeProvider);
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

    private sealed class FakeAuthService(string userId = "user-123") : IGraphAuthService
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
            return Task.FromResult<AuthTokenResult?>(new AuthTokenResult("fake-token", userId, CurrentSessionId));
        }

        public Task<string?> AcquireTokenInteractiveAsync()
        {
            return Task.FromResult<string?>("fake-token");
        }

        public Task<string?> GetCurrentUserIdAsync()
        {
            return Task.FromResult<string?>(userId);
        }

        public Task SignOutAsync()
        {
            return Task.CompletedTask;
        }
    }

    private sealed class GatedCacheStore(
        IUserCacheStore inner,
        Func<Task> onWriteStarting) : IUserCacheStore
    {
        public Task<UserDriveCache?> LoadAsync(string userId, CancellationToken cancellationToken = default)
        {
            return inner.LoadAsync(userId, cancellationToken);
        }

        public async Task ReadModifyWriteAsync(
            string userId,
            Func<UserDriveCache?, UserDriveCache?> transform,
            CancellationToken cancellationToken = default)
        {
            await onWriteStarting().ConfigureAwait(false);
            await inner.ReadModifyWriteAsync(userId, transform, cancellationToken).ConfigureAwait(false);
        }

        public Task DeleteAsync(string userId, CancellationToken cancellationToken = default)
        {
            return inner.DeleteAsync(userId, cancellationToken);
        }
    }

    private sealed class FakeGraphService : IGraphService
    {
        public DriveItem? RootDrive { get; set; } = CreateRootDrive("drive-1", "root-1");
        public Func<DriveItem?>? RootDriveFactory { get; set; }
        public Func<CancellationToken, Task<DriveItem?>>? RootDriveAsyncFactory { get; set; }
        public Action? OnRootDriveRequested { get; set; }
        public IReadOnlyList<DriveItem> SharedDrives { get; set; } = Array.Empty<DriveItem>();
        public Func<string, string, CancellationToken, Task<IReadOnlyList<DriveItem>?>>? ChildrenFactory { get; set; }

        public Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(
            string driveId,
            string itemId,
            CancellationToken cancellationToken = default)
        {
            if (ChildrenFactory is not null)
                return ChildrenFactory(driveId, itemId, cancellationToken);

            return Task.FromResult<IReadOnlyList<DriveItem>?>(null);
        }

        public Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default)
        {
            OnRootDriveRequested?.Invoke();
            if (RootDriveAsyncFactory is not null)
                return RootDriveAsyncFactory(cancellationToken);

            DriveItem? drive = RootDriveFactory is not null ? RootDriveFactory() : RootDrive;
            return Task.FromResult(drive);
        }

        public Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(SharedDrives);
        }

        public Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }

        public Task<DriveItem?> GetItemInformationAsync(string driveId, string itemId, CancellationToken cancellationToken = default)
        {
            throw new NotImplementedException();
        }
    }
}
