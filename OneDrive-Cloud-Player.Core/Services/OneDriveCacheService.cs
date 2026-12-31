using System.Diagnostics;
using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Per-user OneDrive metadata cache with O(1) folder indexing, empty-folder caching,
/// TTL-based stale-while-revalidate background refreshes, in-flight request deduplication,
/// orphan subtree pruning, and cross-process safe persistence.
/// </summary>
public sealed class OneDriveCacheService : IOneDriveCacheService
{
    private readonly record struct FolderCacheKey(DriveKey Drive, string FolderId);

    private readonly IGraphService _graph;
    private readonly IGraphAuthService _auth;
    private readonly IUserCacheStore _store;
    private readonly OneDriveCacheOptions _options;
    private readonly TimeProvider _timeProvider;

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _flushLock = new(1, 1);

    private UserDriveCache? _currentCache;
    private long _sessionVersion = 1;
    private CancellationTokenSource _sessionCts = new();
    private bool _drivesDirty;
    private readonly HashSet<FolderCacheKey> _dirtyFolders = new();
    private readonly HashSet<FolderCacheKey> _removedFolders = new();

    private Task<IReadOnlyList<CachedDrive>>? _inFlightDriveRefresh;
    private readonly Dictionary<FolderCacheKey, Task<IReadOnlyList<CachedDriveItem>?>> _inFlightFolderFetches = new();
    private readonly HashSet<Task> _backgroundTasks = new();
    private bool _disposed;

    public event EventHandler<DrivesRefreshedEventArgs>? DrivesRefreshed;
    public event EventHandler<FolderRefreshedEventArgs>? FolderRefreshed;
    public event EventHandler? CacheCleared;

    public OneDriveCacheService(
        IGraphService graph,
        IGraphAuthService auth,
        IUserCacheStore store,
        OneDriveCacheOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _graph = graph;
        _auth = auth;
        _store = store;
        _options = options ?? new OneDriveCacheOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        string? userId = await _auth.GetCurrentUserIdAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(userId))
        {
            ResetSession();
            return;
        }

        long sessionBeforeLoad;
        lock (_stateLock)
        {
            if (_disposed)
                return;

            if (IsActiveUserCacheLocked(userId))
                return;

            sessionBeforeLoad = _sessionVersion;
        }

        UserDriveCache? loaded = null;
        try
        {
            loaded = await _store.LoadAsync(userId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Failed to load user cache from disk, starting with empty cache: {ex.Message}");
        }

        string? confirmedUserId = await _auth.GetCurrentUserIdAsync().ConfigureAwait(false);
        if (!string.Equals(confirmedUserId, userId, StringComparison.Ordinal))
            return;

        CancellationTokenSource? oldCts = null;
        lock (_stateLock)
        {
            if (_disposed)
                return;

            if (IsActiveUserCacheLocked(userId))
                return;

            // If ClearCurrentUserCacheAsync or ResetSession ran while LoadAsync was in flight,
            // do not install the stale snapshot read before that state change.
            if (_sessionVersion != sessionBeforeLoad)
            {
                loaded = null;
            }

            oldCts = AdvanceSessionLocked(createReplacementCts: true);
            _currentCache = loaded ?? new UserDriveCache(userId);
        }

        CancelAndDispose(oldCts);
    }

    public async Task<IReadOnlyList<CachedDrive>> GetDrivesAsync(CancellationToken cancellationToken = default)
    {
        (UserDriveCache? cache, long sessionVersion, CancellationToken sessionToken) =
            await EnsureActiveCacheAsync(cancellationToken).ConfigureAwait(false);
        if (cache is null)
            return Array.Empty<CachedDrive>();

        List<CachedDrive>? cachedDrives = null;
        lock (_stateLock)
        {
            if (IsSessionActiveLocked(cache, sessionVersion) && cache.Drives.Count > 0)
            {
                cachedDrives = cache.Drives.Select(d => d.Drive.Clone()).ToList();

                if (IsStale(cache.DrivesCachedAtUtc))
                {
                    ScheduleBackgroundDriveRefreshLocked(cache, sessionVersion, sessionToken);
                }
            }
        }

        if (cachedDrives is not null)
            return cachedDrives;

        return await RefreshDrivesCoreAsync(cache, sessionVersion, sessionToken, notifyOnChange: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CachedDrive>> RefreshDrivesAsync(CancellationToken cancellationToken = default)
    {
        (UserDriveCache? cache, long sessionVersion, CancellationToken sessionToken) =
            await EnsureActiveCacheAsync(cancellationToken).ConfigureAwait(false);
        if (cache is null)
            return Array.Empty<CachedDrive>();

        return await RefreshDrivesCoreAsync(cache, sessionVersion, sessionToken, notifyOnChange: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CachedDriveItem>?> GetFolderItemsAsync(
        CachedDrive drive,
        string folderItemId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drive);

        (UserDriveCache? cache, long sessionVersion, CancellationToken sessionToken) =
            await EnsureActiveCacheAsync(cancellationToken).ConfigureAwait(false);
        if (cache is null)
            return null;

        DriveKey driveKey = DriveKey.FromDrive(drive);
        List<CachedDriveItem>? cachedItems = null;
        bool driveExists = false;

        lock (_stateLock)
        {
            if (IsSessionActiveLocked(cache, sessionVersion))
            {
                CachedDriveData? driveData = FindDriveLocked(cache, driveKey);
                if (driveData is not null)
                {
                    driveExists = true;
                    if (driveData.Folders.TryGetValue(folderItemId, out CachedFolder? cachedFolder))
                    {
                        cachedItems = cachedFolder.Items.Select(i => i.Clone()).ToList();
                        if (IsStale(cachedFolder.CachedAtUtc))
                        {
                            ScheduleBackgroundFolderRefreshLocked(cache, sessionVersion, sessionToken, driveKey, folderItemId);
                        }
                    }
                }
            }
        }

        if (!driveExists)
            return null;

        if (cachedItems is not null)
            return cachedItems;

        return await RefreshFolderCoreAsync(
                cache,
                sessionVersion,
                sessionToken,
                driveKey,
                folderItemId,
                notifyOnChange: false,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CachedDriveItem>?> RefreshFolderItemsAsync(
        CachedDrive drive,
        string folderItemId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(drive);

        (UserDriveCache? cache, long sessionVersion, CancellationToken sessionToken) =
            await EnsureActiveCacheAsync(cancellationToken).ConfigureAwait(false);
        if (cache is null)
            return null;

        DriveKey driveKey = DriveKey.FromDrive(drive);
        lock (_stateLock)
        {
            if (!IsSessionActiveLocked(cache, sessionVersion))
                return null;

            if (FindDriveLocked(cache, driveKey) is null)
                return null;
        }

        return await RefreshFolderCoreAsync(
                cache,
                sessionVersion,
                sessionToken,
                driveKey,
                folderItemId,
                notifyOnChange: false,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ClearCurrentUserCacheAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? initialUserId;
        CancellationTokenSource? preLockCts;

        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            initialUserId = _currentCache?.UserId;
            preLockCts = AdvanceSessionLocked(createReplacementCts: true);
        }

        CancelAndDispose(preLockCts);

        await _flushLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? userId;
            CancellationTokenSource? oldCts;

            lock (_stateLock)
            {
                if (_disposed)
                {
                    return;
                }

                userId = _currentCache?.UserId ?? initialUserId;
                oldCts = AdvanceSessionLocked(createReplacementCts: true);
                _currentCache = string.IsNullOrEmpty(userId) ? null : new UserDriveCache(userId);
            }

            CancelAndDispose(oldCts);

            if (string.IsNullOrEmpty(userId))
            {
                userId = await _auth.GetCurrentUserIdAsync().ConfigureAwait(false);
            }

            if (!string.IsNullOrEmpty(userId))
            {
                await _store.DeleteAsync(userId, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _flushLock.Release();
        }

        CacheCleared?.Invoke(this, EventArgs.Empty);
    }

    public Task FlushAsync(CancellationToken cancellationToken = default)
    {
        return FlushCoreAsync(expectedSessionVersion: null, cancellationToken);
    }

    public void ResetSession()
    {
        CancellationTokenSource? oldCts;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            oldCts = AdvanceSessionLocked(createReplacementCts: true);
            _currentCache = null;
        }

        CancelAndDispose(oldCts);
    }

    internal async Task WaitForBackgroundWorkAsync()
    {
        Task[] pending;
        lock (_stateLock)
        {
            pending = _backgroundTasks.ToArray();
        }

        if (pending.Length > 0)
        {
            await Task.WhenAll(pending).ConfigureAwait(false);
        }
    }

    private async Task<(UserDriveCache? Cache, long SessionVersion, CancellationToken SessionToken)> EnsureActiveCacheAsync(
        CancellationToken cancellationToken)
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return (null, 0, CancellationToken.None);
            }

            if (_currentCache is not null)
            {
                return (_currentCache, _sessionVersion, _sessionCts.Token);
            }
        }

        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        lock (_stateLock)
        {
            if (_disposed || _currentCache is null)
            {
                return (null, 0, CancellationToken.None);
            }

            return (_currentCache, _sessionVersion, _sessionCts.Token);
        }
    }

    private bool IsStale(DateTimeOffset? cachedAtUtc)
    {
        if (!cachedAtUtc.HasValue)
        {
            return true;
        }

        if (_options.StaleAfter <= TimeSpan.Zero)
        {
            return true;
        }

        return (_timeProvider.GetUtcNow() - cachedAtUtc.Value) >= _options.StaleAfter;
    }

    private void ScheduleBackgroundDriveRefreshLocked(
        UserDriveCache cache,
        long sessionVersion,
        CancellationToken sessionToken)
    {
        if (_inFlightDriveRefresh is not null)
        {
            return;
        }

        TaskCompletionSource<IReadOnlyList<CachedDrive>> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _inFlightDriveRefresh = tcs.Task;
        Task bgTask = Task.Run(
            () => RunDriveRefreshIntoTcsAsync(
                tcs,
                cache,
                sessionVersion,
                sessionToken,
                notifyOnChange: true,
                logBackgroundErrors: true));
        TrackBackgroundTaskLocked(bgTask);
    }

    private void ScheduleBackgroundFolderRefreshLocked(
        UserDriveCache cache,
        long sessionVersion,
        CancellationToken sessionToken,
        DriveKey driveKey,
        string folderItemId)
    {
        FolderCacheKey key = new(driveKey, folderItemId);
        if (_inFlightFolderFetches.ContainsKey(key))
        {
            return;
        }

        TaskCompletionSource<IReadOnlyList<CachedDriveItem>?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _inFlightFolderFetches[key] = tcs.Task;
        Task bgTask = Task.Run(
            () => RunFolderRefreshIntoTcsAsync(
                tcs,
                cache,
                sessionVersion,
                sessionToken,
                driveKey,
                folderItemId,
                notifyOnChange: true,
                logBackgroundErrors: true));
        TrackBackgroundTaskLocked(bgTask);
    }

    private void TrackBackgroundTaskLocked(Task task)
    {
        _backgroundTasks.Add(task);
        _ = task.ContinueWith(
            completed =>
            {
                lock (_stateLock)
                {
                    _backgroundTasks.Remove(completed);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task<IReadOnlyList<CachedDrive>> RefreshDrivesCoreAsync(
        UserDriveCache targetCache,
        long sessionVersion,
        CancellationToken sessionToken,
        bool notifyOnChange,
        CancellationToken callerToken)
    {
        Task<IReadOnlyList<CachedDrive>> sharedTask;
        TaskCompletionSource<IReadOnlyList<CachedDrive>>? ownerTcs = null;

        lock (_stateLock)
        {
            if (!IsSessionActiveLocked(targetCache, sessionVersion))
                return Array.Empty<CachedDrive>();

            if (_inFlightDriveRefresh is null)
            {
                ownerTcs = new TaskCompletionSource<IReadOnlyList<CachedDrive>>(TaskCreationOptions.RunContinuationsAsynchronously);
                _inFlightDriveRefresh = ownerTcs.Task;
            }

            sharedTask = _inFlightDriveRefresh;
        }

        if (ownerTcs is not null)
        {
            _ = RunDriveRefreshIntoTcsAsync(
                ownerTcs,
                targetCache,
                sessionVersion,
                sessionToken,
                notifyOnChange,
                logBackgroundErrors: false);
        }

        return await sharedTask.WaitAsync(callerToken).ConfigureAwait(false);
    }

    private async Task RunDriveRefreshIntoTcsAsync(
        TaskCompletionSource<IReadOnlyList<CachedDrive>> tcs,
        UserDriveCache targetCache,
        long sessionVersion,
        CancellationToken sessionToken,
        bool notifyOnChange,
        bool logBackgroundErrors)
    {
        try
        {
            IReadOnlyList<CachedDrive> result = await ExecuteDriveRefreshAsync(
                    targetCache,
                    sessionVersion,
                    sessionToken,
                    notifyOnChange)
                .ConfigureAwait(false);
            ClearInFlightDriveRefresh(sessionVersion, tcs.Task);
            tcs.TrySetResult(result);
        }
        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
        {
            ClearInFlightDriveRefresh(sessionVersion, tcs.Task);
            tcs.TrySetResult(Array.Empty<CachedDrive>());
        }
        catch (Exception ex)
        {
            if (logBackgroundErrors)
            {
                Debug.WriteLine($"Background drive cache update failed: {ex.Message}");
            }

            ClearInFlightDriveRefresh(sessionVersion, tcs.Task);
            tcs.TrySetException(ex);
            // Mark observed on the shared task so unobserved-exception hooks don't fire if all callers canceled early.
            _ = tcs.Task.Exception;
        }
    }

    private void ClearInFlightDriveRefresh(long sessionVersion, Task<IReadOnlyList<CachedDrive>> task)
    {
        lock (_stateLock)
        {
            if (_sessionVersion == sessionVersion && ReferenceEquals(_inFlightDriveRefresh, task))
            {
                _inFlightDriveRefresh = null;
            }
        }
    }

    private async Task<IReadOnlyList<CachedDrive>> ExecuteDriveRefreshAsync(
        UserDriveCache targetCache,
        long sessionVersion,
        CancellationToken sessionToken,
        bool notifyOnChange)
    {
        if (sessionToken.IsCancellationRequested)
        {
            return Array.Empty<CachedDrive>();
        }

        List<CachedDrive> fetchedDrives = await FetchDrivesFromGraphAsync(sessionToken).ConfigureAwait(false);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        List<CachedDrive> snapshot;
        bool changed;

        lock (_stateLock)
        {
            if (!IsSessionActiveLocked(targetCache, sessionVersion))
                return Array.Empty<CachedDrive>();

            List<CachedDrive> previousDrives = targetCache.Drives.Select(d => d.Drive).ToList();
            changed = !DrivesEqual(previousDrives, fetchedDrives);

            MergeDriveListLocked(targetCache, fetchedDrives, now);
            _drivesDirty = true;
            snapshot = targetCache.Drives.Select(d => d.Drive.Clone()).ToList();
        }

        await FlushCoreAsync(sessionVersion, sessionToken).ConfigureAwait(false);
        if (ShouldNotifyChange(notifyOnChange, changed, sessionVersion))
        {
            DrivesRefreshed?.Invoke(this, new DrivesRefreshedEventArgs(targetCache.UserId, snapshot));
        }

        return snapshot;
    }

    private async Task<IReadOnlyList<CachedDriveItem>?> RefreshFolderCoreAsync(
        UserDriveCache targetCache,
        long sessionVersion,
        CancellationToken sessionToken,
        DriveKey driveKey,
        string folderItemId,
        bool notifyOnChange,
        CancellationToken callerToken)
    {
        FolderCacheKey key = new(driveKey, folderItemId);
        Task<IReadOnlyList<CachedDriveItem>?> sharedTask;
        TaskCompletionSource<IReadOnlyList<CachedDriveItem>?>? ownerTcs = null;

        lock (_stateLock)
        {
            if (!IsSessionActiveLocked(targetCache, sessionVersion))
                return null;

            if (!_inFlightFolderFetches.TryGetValue(key, out Task<IReadOnlyList<CachedDriveItem>?>? existing))
            {
                ownerTcs = new TaskCompletionSource<IReadOnlyList<CachedDriveItem>?>(TaskCreationOptions.RunContinuationsAsynchronously);
                existing = ownerTcs.Task;
                _inFlightFolderFetches[key] = existing;
            }

            sharedTask = existing;
        }

        if (ownerTcs is not null)
        {
            _ = RunFolderRefreshIntoTcsAsync(
                ownerTcs,
                targetCache,
                sessionVersion,
                sessionToken,
                driveKey,
                folderItemId,
                notifyOnChange,
                logBackgroundErrors: false);
        }

        return await sharedTask.WaitAsync(callerToken).ConfigureAwait(false);
    }

    private async Task RunFolderRefreshIntoTcsAsync(
        TaskCompletionSource<IReadOnlyList<CachedDriveItem>?> tcs,
        UserDriveCache targetCache,
        long sessionVersion,
        CancellationToken sessionToken,
        DriveKey driveKey,
        string folderItemId,
        bool notifyOnChange,
        bool logBackgroundErrors)
    {
        FolderCacheKey key = new(driveKey, folderItemId);
        try
        {
            IReadOnlyList<CachedDriveItem>? result = await ExecuteFolderRefreshAsync(
                    targetCache,
                    sessionVersion,
                    sessionToken,
                    driveKey,
                    folderItemId,
                    notifyOnChange)
                .ConfigureAwait(false);
            ClearInFlightFolderFetch(sessionVersion, key, tcs.Task);
            tcs.TrySetResult(result);
        }
        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
        {
            ClearInFlightFolderFetch(sessionVersion, key, tcs.Task);
            tcs.TrySetResult(null);
        }
        catch (Exception ex)
        {
            if (logBackgroundErrors)
            {
                Debug.WriteLine($"Background folder cache update failed: {ex.Message}");
            }

            ClearInFlightFolderFetch(sessionVersion, key, tcs.Task);
            tcs.TrySetException(ex);
            _ = tcs.Task.Exception;
        }
    }

    private void ClearInFlightFolderFetch(
        long sessionVersion,
        FolderCacheKey key,
        Task<IReadOnlyList<CachedDriveItem>?> task)
    {
        lock (_stateLock)
        {
            if (_sessionVersion != sessionVersion)
                return;

            if (!_inFlightFolderFetches.TryGetValue(key, out Task<IReadOnlyList<CachedDriveItem>?>? current))
                return;

            if (ReferenceEquals(current, task))
            {
                _inFlightFolderFetches.Remove(key);
            }
        }
    }

    private async Task<IReadOnlyList<CachedDriveItem>?> ExecuteFolderRefreshAsync(
        UserDriveCache targetCache,
        long sessionVersion,
        CancellationToken sessionToken,
        DriveKey driveKey,
        string folderItemId,
        bool notifyOnChange)
    {
        if (sessionToken.IsCancellationRequested)
            return null;

        FolderCacheKey key = new(driveKey, folderItemId);
        IReadOnlyList<DriveItem>? graphItems = await _graph
            .GetChildrenOfItemAsync(driveKey.DriveId, folderItemId, sessionToken)
            .ConfigureAwait(false);
        if (graphItems is null)
            return null;

        List<CachedDriveItem> mappedItems = new();
        foreach (DriveItem graphItem in graphItems)
        {
            CachedDriveItem? converted = GraphItemMapper.MapDriveItem(graphItem, folderItemId);
            if (converted is not null)
            {
                mappedItems.Add(converted);
            }
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        List<CachedDriveItem> snapshot;
        bool changed;

        lock (_stateLock)
        {
            if (!IsSessionActiveLocked(targetCache, sessionVersion))
                return null;

            CachedDriveData? driveData = FindDriveLocked(targetCache, driveKey);
            if (driveData is null)
                return null;

            driveData.Folders.TryGetValue(folderItemId, out CachedFolder? previousFolder);
            changed = previousFolder is null || !ItemsEqual(previousFolder.Items, mappedItems);

            driveData.Folders[folderItemId] = new CachedFolder
            {
                FolderId = folderItemId,
                CachedAtUtc = now,
                Items = mappedItems
            };

            _removedFolders.Remove(key);
            _dirtyFolders.Add(key);

            PruneOrphanedSubfoldersLocked(driveData, driveKey, previousFolder, mappedItems);
            snapshot = mappedItems.Select(i => i.Clone()).ToList();
        }

        await FlushCoreAsync(sessionVersion, sessionToken).ConfigureAwait(false);

        if (ShouldNotifyChange(notifyOnChange, changed, sessionVersion))
        {
            FolderRefreshed?.Invoke(
                this,
                new FolderRefreshedEventArgs(targetCache.UserId, driveKey, folderItemId, snapshot));
        }

        return snapshot;
    }

    private async Task<List<CachedDrive>> FetchDrivesFromGraphAsync(CancellationToken cancellationToken)
    {
        DriveItem? rootDrive = await _graph.GetUserRootDriveAsync(cancellationToken).ConfigureAwait(false);
        if (!IsValidRootDrive(rootDrive))
            throw new InvalidOperationException("Failed to retrieve the user's OneDrive root drive.");

        List<DriveItem> graphDrives = [rootDrive!];

        IReadOnlyList<DriveItem> sharedDrives = await _graph.GetSharedDrivesAsync(cancellationToken).ConfigureAwait(false);
        foreach (DriveItem shared in sharedDrives)
        {
            if (shared.Folder is not null)
            {
                graphDrives.Add(shared);
            }
        }

        return graphDrives.Select(GraphItemMapper.MapDrive).ToList();
    }

    private static bool IsValidRootDrive(DriveItem? rootDrive)
    {
        if (rootDrive is null)
            return false;

        if (string.IsNullOrEmpty(rootDrive.Id))
            return false;

        return !string.IsNullOrEmpty(rootDrive.ParentReference?.DriveId);
    }

    private async Task FlushCoreAsync(long? expectedSessionVersion, CancellationToken cancellationToken)
    {
        await _flushLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        long capturedSessionVersion = 0;
        bool drivesDirty = false;
        HashSet<FolderCacheKey>? dirtyFolders = null;
        HashSet<FolderCacheKey>? removedFolders = null;

        try
        {
            UserDriveCache? localSnapshot;
            string userId;

            lock (_stateLock)
            {
                if (_currentCache is null)
                    return;

                if (expectedSessionVersion.HasValue && _sessionVersion != expectedSessionVersion.Value)
                    return;

                if (!HasPendingChangesLocked())
                    return;

                capturedSessionVersion = _sessionVersion;
                userId = _currentCache.UserId;
                drivesDirty = _drivesDirty;
                dirtyFolders = new HashSet<FolderCacheKey>(_dirtyFolders);
                removedFolders = new HashSet<FolderCacheKey>(_removedFolders);

                _drivesDirty = false;
                _dirtyFolders.Clear();
                _removedFolders.Clear();

                localSnapshot = _currentCache.Clone();
            }

            await _store.ReadModifyWriteAsync(
                userId,
                diskCache => MergeDirtyEntries(diskCache, localSnapshot, drivesDirty, dirtyFolders, removedFolders),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RestoreDirtyFlagsIfSameSession(capturedSessionVersion, drivesDirty, dirtyFolders, removedFolders);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RestoreDirtyFlagsIfSameSession(capturedSessionVersion, drivesDirty, dirtyFolders, removedFolders);
            Debug.WriteLine($"Failed to persist user cache: {ex.Message}");
        }
        finally
        {
            _flushLock.Release();
        }
    }

    private void RestoreDirtyFlagsIfSameSession(
        long capturedSessionVersion,
        bool drivesDirty,
        HashSet<FolderCacheKey>? dirtyFolders,
        HashSet<FolderCacheKey>? removedFolders)
    {
        lock (_stateLock)
        {
            if (_disposed || _sessionVersion != capturedSessionVersion)
            {
                return;
            }

            if (drivesDirty)
            {
                _drivesDirty = true;
            }

            if (removedFolders is not null)
            {
                foreach (FolderCacheKey removed in removedFolders)
                {
                    if (!_dirtyFolders.Contains(removed))
                    {
                        _removedFolders.Add(removed);
                    }
                }
            }

            if (dirtyFolders is not null)
            {
                foreach (FolderCacheKey dirty in dirtyFolders)
                {
                    if (!_removedFolders.Contains(dirty))
                    {
                        _dirtyFolders.Add(dirty);
                    }
                }
            }
        }
    }

    private static UserDriveCache MergeDirtyEntries(
        UserDriveCache? diskCache,
        UserDriveCache localSnapshot,
        bool drivesDirty,
        HashSet<FolderCacheKey> dirtyFolders,
        HashSet<FolderCacheKey> removedFolders)
    {
        if (diskCache is null)
        {
            return localSnapshot;
        }

        Dictionary<DriveKey, CachedDriveData> diskDrivesByKey = BuildDriveMap(diskCache.Drives);
        Dictionary<DriveKey, CachedDriveData> localDrivesByKey = BuildDriveMap(localSnapshot.Drives);

        if (drivesDirty)
        {
            List<CachedDriveData> refreshedDrives = new(localSnapshot.Drives.Count);
            foreach (CachedDriveData localDrive in localSnapshot.Drives)
            {
                DriveKey key = DriveKey.FromDrive(localDrive.Drive);
                if (diskDrivesByKey.TryGetValue(key, out CachedDriveData? existingDiskDrive))
                {
                    refreshedDrives.Add(new CachedDriveData
                    {
                        Drive = localDrive.Drive.Clone(),
                        Folders = existingDiskDrive.Folders
                    });
                }
                else
                {
                    refreshedDrives.Add(localDrive.Clone());
                }
            }

            diskCache.Drives = refreshedDrives;
            diskCache.DrivesCachedAtUtc = localSnapshot.DrivesCachedAtUtc;
            diskDrivesByKey = BuildDriveMap(diskCache.Drives);
        }

        foreach (FolderCacheKey removedKey in removedFolders)
        {
            if (diskDrivesByKey.TryGetValue(removedKey.Drive, out CachedDriveData? diskDrive))
            {
                diskDrive.Folders.Remove(removedKey.FolderId);
            }
        }

        foreach (FolderCacheKey dirtyKey in dirtyFolders)
        {
            if (!localDrivesByKey.TryGetValue(dirtyKey.Drive, out CachedDriveData? localDrive))
                continue;

            if (!localDrive.Folders.TryGetValue(dirtyKey.FolderId, out CachedFolder? localFolder))
                continue;

            if (!diskDrivesByKey.TryGetValue(dirtyKey.Drive, out CachedDriveData? diskDrive))
            {
                diskDrive = new CachedDriveData { Drive = localDrive.Drive.Clone() };
                diskCache.Drives.Add(diskDrive);
                diskDrivesByKey[dirtyKey.Drive] = diskDrive;
            }

            bool hasExistingDiskFolder = diskDrive.Folders.TryGetValue(dirtyKey.FolderId, out CachedFolder? existingDiskFolder);
            if (!hasExistingDiskFolder || localFolder.CachedAtUtc >= existingDiskFolder!.CachedAtUtc)
            {
                diskDrive.Folders[dirtyKey.FolderId] = localFolder.Clone();
            }
        }

        return diskCache;
    }

    private void PruneOrphanedSubfoldersLocked(
        CachedDriveData driveData,
        DriveKey driveKey,
        CachedFolder? previousFolder,
        List<CachedDriveItem> updatedItems)
    {
        if (previousFolder is null)
            return;

        HashSet<string> currentChildFolderIds = new(StringComparer.Ordinal);
        foreach (CachedDriveItem item in updatedItems)
        {
            if (!item.IsFolder || string.IsNullOrEmpty(item.ItemId))
                continue;

            currentChildFolderIds.Add(item.ItemId);
        }

        Queue<string> candidates = new();
        foreach (CachedDriveItem oldItem in previousFolder.Items)
        {
            if (!oldItem.IsFolder || string.IsNullOrEmpty(oldItem.ItemId))
                continue;

            if (currentChildFolderIds.Contains(oldItem.ItemId))
                continue;

            candidates.Enqueue(oldItem.ItemId);
        }

        while (candidates.Count > 0)
        {
            string candidateId = candidates.Dequeue();
            if (string.Equals(candidateId, driveKey.RootItemId, StringComparison.Ordinal))
                continue;

            if (!driveData.Folders.TryGetValue(candidateId, out CachedFolder? candidateFolder))
                continue;

            // Keep the subfolder if another cached folder in the same drive now references it (e.g., moved folder).
            if (IsReferencedByAnotherCachedFolder(driveData, candidateId))
                continue;

            driveData.Folders.Remove(candidateId);
            FolderCacheKey removedKey = new(driveKey, candidateId);
            _dirtyFolders.Remove(removedKey);
            _removedFolders.Add(removedKey);

            foreach (CachedDriveItem child in candidateFolder.Items)
            {
                if (!child.IsFolder || string.IsNullOrEmpty(child.ItemId))
                    continue;

                candidates.Enqueue(child.ItemId);
            }
        }
    }

    private static bool IsReferencedByAnotherCachedFolder(CachedDriveData driveData, string folderId)
    {
        foreach ((string cachedFolderId, CachedFolder folder) in driveData.Folders)
        {
            if (string.Equals(cachedFolderId, folderId, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (CachedDriveItem item in folder.Items)
            {
                if (item.IsFolder && string.Equals(item.ItemId, folderId, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void MergeDriveListLocked(
        UserDriveCache userCache,
        List<CachedDrive> updatedDrives,
        DateTimeOffset cachedAtUtc)
    {
        Dictionary<DriveKey, Dictionary<string, CachedFolder>> existingFoldersByDrive = new();
        foreach (CachedDriveData existing in userCache.Drives)
        {
            existingFoldersByDrive[DriveKey.FromDrive(existing.Drive)] = existing.Folders;
        }

        List<CachedDriveData> merged = new(updatedDrives.Count);
        foreach (CachedDrive drive in updatedDrives)
        {
            DriveKey key = DriveKey.FromDrive(drive);
            CachedDriveData entry = new() { Drive = drive };
            if (existingFoldersByDrive.TryGetValue(key, out Dictionary<string, CachedFolder>? folders))
            {
                entry.Folders = folders;
            }

            merged.Add(entry);
        }

        userCache.Drives = merged;
        userCache.DrivesCachedAtUtc = cachedAtUtc;
    }

    private static CachedDriveData? FindDriveLocked(UserDriveCache cache, DriveKey driveKey)
    {
        foreach (CachedDriveData driveData in cache.Drives)
        {
            if (DriveKey.FromDrive(driveData.Drive) == driveKey)
            {
                return driveData;
            }
        }

        return null;
    }

    private static Dictionary<DriveKey, CachedDriveData> BuildDriveMap(List<CachedDriveData> drives)
    {
        Dictionary<DriveKey, CachedDriveData> map = new(drives.Count);
        foreach (CachedDriveData drive in drives)
        {
            map[DriveKey.FromDrive(drive.Drive)] = drive;
        }

        return map;
    }

    private static bool DrivesEqual(IReadOnlyList<CachedDrive> left, IReadOnlyList<CachedDrive> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!left[i].MetadataEquals(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ItemsEqual(IReadOnlyList<CachedDriveItem> left, IReadOnlyList<CachedDriveItem> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int i = 0; i < left.Count; i++)
        {
            if (!left[i].ContentEquals(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsActiveUserCacheLocked(string userId)
    {
        if (_currentCache is null)
            return false;

        return string.Equals(_currentCache.UserId, userId, StringComparison.Ordinal);
    }

    private bool IsSessionActiveLocked(UserDriveCache targetCache, long sessionVersion)
    {
        if (_disposed)
            return false;

        if (_sessionVersion != sessionVersion)
            return false;

        return ReferenceEquals(_currentCache, targetCache);
    }

    private bool HasPendingChangesLocked()
    {
        if (_drivesDirty)
            return true;

        if (_dirtyFolders.Count > 0)
            return true;

        return _removedFolders.Count > 0;
    }

    private bool ShouldNotifyChange(bool notifyOnChange, bool changed, long sessionVersion)
    {
        if (!notifyOnChange || !changed)
            return false;

        return IsCurrentSession(sessionVersion);
    }

    private bool IsCurrentSession(long sessionVersion)
    {
        lock (_stateLock)
        {
            if (_disposed)
                return false;

            return _sessionVersion == sessionVersion;
        }
    }

    private CancellationTokenSource AdvanceSessionLocked(bool createReplacementCts)
    {
        _sessionVersion++;
        _drivesDirty = false;
        _dirtyFolders.Clear();
        _removedFolders.Clear();
        _inFlightDriveRefresh = null;
        _inFlightFolderFetches.Clear();

        CancellationTokenSource oldCts = _sessionCts;
        if (createReplacementCts)
        {
            _sessionCts = new CancellationTokenSource();
        }

        return oldCts;
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? oldCts;
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            oldCts = AdvanceSessionLocked(createReplacementCts: false);
            _currentCache = null;
        }

        CancelAndDispose(oldCts);
    }
}
