using System.Diagnostics;
using System.Text.Json;
using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

public class CacheHelper
{
    private readonly record struct DirtyFolderKey(string UserId, string DriveId, string DriveRootId, string ParentItemId);

    private const string CacheFileName = "graphcache.json";
    private static readonly JsonSerializerOptions CacheJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IGraphService _graph;
    private readonly IGraphAuthService _auth;
    private readonly JsonHandler _jsonHandler;
    private readonly object _cacheLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly HashSet<string> _dirtyDriveListUsers = new(StringComparer.Ordinal);
    private readonly HashSet<DirtyFolderKey> _dirtyParentFolders = new();

    public string? CurrentUserId { get; private set; }
    public OneDriveCache? CurrentUserCache { get; private set; }
    public List<OneDriveCache> Cache { get; private set; } = new();

    public bool HasCacheEntries
    {
        get
        {
            lock (_cacheLock)
            {
                return Cache.Count > 0;
            }
        }
    }

    public CacheHelper(IGraphService graph, IGraphAuthService auth, JsonHandler jsonHandler)
    {
        _graph = graph;
        _auth = auth;
        _jsonHandler = jsonHandler;
    }

    /// <summary>
    /// Initializes the cache for the current signed-in user.
    /// </summary>
    public async Task InitializeAsync(bool hasAlreadyLoggedIn)
    {
        await SetCurrentUserIdAsync().ConfigureAwait(false);

        if (!hasAlreadyLoggedIn)
        {
            await ReadGraphCacheAsync().ConfigureAwait(false);
        }

        if (string.IsNullOrEmpty(CurrentUserId))
        {
            return;
        }

        lock (_cacheLock)
        {
            if (Cache.Count == 0)
            {
                CreateEmptyUserCacheLocked(CurrentUserId);
            }
            else
            {
                SetCurrentCacheLocked(CurrentUserId);
            }
        }
    }

    public async Task SetCurrentUserIdAsync()
    {
        CurrentUserId = await _auth.GetCurrentUserIdAsync().ConfigureAwait(false);
    }

    public void SetCurrentCache(string currentUserId)
    {
        lock (_cacheLock)
        {
            SetCurrentCacheLocked(currentUserId);
        }
    }

    private void SetCurrentCacheLocked(string currentUserId)
    {
        CurrentUserCache = Cache.FirstOrDefault(userCache => userCache.UserId.Equals(currentUserId, StringComparison.Ordinal));
        if (CurrentUserCache is null)
        {
            CreateEmptyUserCacheLocked(currentUserId);
        }
    }

    public void CreateEmptyUserCache(string currentUserId)
    {
        lock (_cacheLock)
        {
            CreateEmptyUserCacheLocked(currentUserId);
        }
    }

    private void CreateEmptyUserCacheLocked(string currentUserId)
    {
        CurrentUserCache = new OneDriveCache(currentUserId);
        Cache.Add(CurrentUserCache);
    }

    public void ResetCache()
    {
        lock (_cacheLock)
        {
            CurrentUserCache = null;
            CurrentUserId = null;
        }
    }

    public async Task ReadGraphCacheAsync()
    {
        string? jsonGraphCache = await _jsonHandler.ReadJsonAsync(CacheFileName).ConfigureAwait(false);
        if (jsonGraphCache is null)
        {
            return;
        }

        try
        {
            List<OneDriveCache>? deserialized = JsonSerializer.Deserialize<List<OneDriveCache>>(jsonGraphCache, CacheJsonOptions);
            if (deserialized is not null)
            {
                lock (_cacheLock)
                {
                    Cache = deserialized;
                }
            }
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"Failed to deserialize graphcache.json: {ex.Message}");
        }
    }

    public async Task WriteGraphCacheAsync()
    {
        await _writeLock.WaitAsync().ConfigureAwait(false);
        HashSet<string>? dirtyDriveListUsers = null;
        HashSet<DirtyFolderKey>? dirtyParentFolders = null;

        try
        {
            List<OneDriveCache> localSnapshot;
            lock (_cacheLock)
            {
                if (Cache.Count == 0)
                {
                    return;
                }

                dirtyDriveListUsers = new HashSet<string>(_dirtyDriveListUsers, StringComparer.Ordinal);
                dirtyParentFolders = new HashSet<DirtyFolderKey>(_dirtyParentFolders);
                _dirtyDriveListUsers.Clear();
                _dirtyParentFolders.Clear();

                localSnapshot = CloneCacheList(Cache);
            }

            await _jsonHandler.ReadModifyWriteJsonAsync(CacheFileName, existingJson =>
            {
                List<OneDriveCache>? diskCaches = TryDeserializeCache(existingJson);
                if (diskCaches is null)
                {
                    return JsonSerializer.Serialize(localSnapshot, CacheJsonOptions);
                }

                if (dirtyDriveListUsers.Count == 0 && dirtyParentFolders.Count == 0)
                {
                    return null;
                }

                MergeDirtyEntriesIntoDiskCache(diskCaches, localSnapshot, dirtyDriveListUsers, dirtyParentFolders);
                return JsonSerializer.Serialize(diskCaches, CacheJsonOptions);
            }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (dirtyDriveListUsers is not null || dirtyParentFolders is not null)
            {
                lock (_cacheLock)
                {
                    if (dirtyDriveListUsers is not null)
                    {
                        _dirtyDriveListUsers.UnionWith(dirtyDriveListUsers);
                    }

                    if (dirtyParentFolders is not null)
                    {
                        _dirtyParentFolders.UnionWith(dirtyParentFolders);
                    }
                }
            }

            Debug.WriteLine($"Failed to persist {CacheFileName}: {ex.Message}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static List<OneDriveCache>? TryDeserializeCache(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<OneDriveCache>>(json, CacheJsonOptions);
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"Failed to deserialize {CacheFileName} during merge: {ex.Message}");
            return null;
        }
    }

    private static void MergeDirtyEntriesIntoDiskCache(
        List<OneDriveCache> diskCaches,
        List<OneDriveCache> localSnapshot,
        HashSet<string> dirtyDriveListUsers,
        HashSet<DirtyFolderKey> dirtyParentFolders)
    {
        Dictionary<string, OneDriveCache> localUsersById = new(StringComparer.Ordinal);
        foreach (OneDriveCache user in localSnapshot)
        {
            localUsersById[user.UserId] = user;
        }

        Dictionary<string, OneDriveCache> diskUsersById = new(StringComparer.Ordinal);
        foreach (OneDriveCache user in diskCaches)
        {
            diskUsersById[user.UserId] = user;
        }

        HashSet<string> affectedUsers = new(dirtyDriveListUsers, StringComparer.Ordinal);
        foreach (DirtyFolderKey folderKey in dirtyParentFolders)
        {
            affectedUsers.Add(folderKey.UserId);
        }

        foreach (string userId in affectedUsers)
        {
            if (!localUsersById.TryGetValue(userId, out OneDriveCache? localUser))
            {
                continue;
            }

            if (!diskUsersById.TryGetValue(userId, out OneDriveCache? diskUser))
            {
                diskUser = new OneDriveCache(userId);
                diskCaches.Add(diskUser);
                diskUsersById[userId] = diskUser;
            }

            Dictionary<(string DriveId, string Id), CachedDrive> diskDrivesByKey = BuildDriveMap(diskUser.Drives);

            if (dirtyDriveListUsers.Contains(userId))
            {
                List<CachedDrive> refreshedDrives = new();
                foreach (CachedDrive localDrive in localUser.Drives)
                {
                    CachedDrive mergedDrive = CloneDriveMetadata(localDrive);
                    if (diskDrivesByKey.TryGetValue((localDrive.DriveId, localDrive.Id), out CachedDrive? existingDiskDrive))
                    {
                        mergedDrive.ItemList = existingDiskDrive.ItemList;
                    }
                    else
                    {
                        mergedDrive.ItemList = CloneItems(localDrive.ItemList);
                    }

                    refreshedDrives.Add(mergedDrive);
                }

                diskUser.Drives = refreshedDrives;
                diskDrivesByKey = BuildDriveMap(diskUser.Drives);
            }

            Dictionary<(string DriveId, string Id), CachedDrive> localDrivesByKey = BuildDriveMap(localUser.Drives);
            foreach (DirtyFolderKey folderKey in dirtyParentFolders)
            {
                if (!folderKey.UserId.Equals(userId, StringComparison.Ordinal))
                {
                    continue;
                }

                (string DriveId, string Id) driveKey = (folderKey.DriveId, folderKey.DriveRootId);
                if (!localDrivesByKey.TryGetValue(driveKey, out CachedDrive? localDrive))
                {
                    continue;
                }

                if (!diskDrivesByKey.TryGetValue(driveKey, out CachedDrive? diskDrive))
                {
                    diskDrive = CloneDriveMetadata(localDrive);
                    diskUser.Drives.Add(diskDrive);
                    diskDrivesByKey[driveKey] = diskDrive;
                }

                diskDrive.ItemList.RemoveAll(item => item.ParentItemId.Equals(folderKey.ParentItemId, StringComparison.Ordinal));
                foreach (CachedDriveItem localItem in localDrive.ItemList)
                {
                    if (localItem.ParentItemId.Equals(folderKey.ParentItemId, StringComparison.Ordinal))
                    {
                        diskDrive.ItemList.Add(CloneItem(localItem));
                    }
                }
            }
        }
    }

    private static Dictionary<(string DriveId, string Id), CachedDrive> BuildDriveMap(List<CachedDrive> drives)
    {
        Dictionary<(string DriveId, string Id), CachedDrive> map = new();
        foreach (CachedDrive drive in drives)
        {
            map[(drive.DriveId, drive.Id)] = drive;
        }

        return map;
    }

    private static List<OneDriveCache> CloneCacheList(List<OneDriveCache> source)
    {
        List<OneDriveCache> copy = new(source.Count);
        foreach (OneDriveCache userCache in source)
        {
            OneDriveCache userCopy = new(userCache.UserId);
            foreach (CachedDrive drive in userCache.Drives)
            {
                CachedDrive driveCopy = CloneDriveMetadata(drive);
                driveCopy.ItemList = CloneItems(drive.ItemList);
                userCopy.Drives.Add(driveCopy);
            }

            copy.Add(userCopy);
        }

        return copy;
    }

    private static CachedDrive CloneDriveMetadata(CachedDrive drive) => new()
    {
        DriveId = drive.DriveId,
        Id = drive.Id,
        DriveName = drive.DriveName,
        OwnerName = drive.OwnerName,
        IsSharedFolder = drive.IsSharedFolder,
        ChildrenCount = drive.ChildrenCount
    };

    private static List<CachedDriveItem> CloneItems(List<CachedDriveItem> items)
    {
        List<CachedDriveItem> copy = new(items.Count);
        foreach (CachedDriveItem item in items)
        {
            copy.Add(CloneItem(item));
        }

        return copy;
    }

    private static CachedDriveItem CloneItem(CachedDriveItem item) => new()
    {
        ItemId = item.ItemId,
        ParentItemId = item.ParentItemId,
        IsFolder = item.IsFolder,
        Name = item.Name,
        Size = item.Size,
        ChildCount = item.ChildCount,
        MimeType = item.MimeType
    };

    private static void MergeDriveListLocked(OneDriveCache userCache, List<CachedDrive> updatedDrives)
    {
        Dictionary<(string DriveId, string Id), List<CachedDriveItem>> existingItemsByDrive = new();
        foreach (CachedDrive currentDrive in userCache.Drives)
        {
            existingItemsByDrive[(currentDrive.DriveId, currentDrive.Id)] = currentDrive.ItemList;
        }

        foreach (CachedDrive currentUpdatedDrive in updatedDrives)
        {
            if (existingItemsByDrive.TryGetValue((currentUpdatedDrive.DriveId, currentUpdatedDrive.Id), out List<CachedDriveItem>? listToRestore))
            {
                currentUpdatedDrive.ItemList = listToRestore;
            }
        }

        userCache.Drives = updatedDrives;
    }

    public async Task<List<CachedDrive>> GetDrivesAsync()
    {
        OneDriveCache? targetUserCache;
        List<CachedDrive>? cachedDrives = null;
        lock (_cacheLock)
        {
            targetUserCache = CurrentUserCache;
            if (targetUserCache is not null && targetUserCache.Drives.Count != 0)
            {
                cachedDrives = targetUserCache.Drives.ToList();
            }
        }

        if (cachedDrives is null)
        {
            cachedDrives = await GetDrivesFromGraphAsync().ConfigureAwait(false);
            bool merged = false;
            lock (_cacheLock)
            {
                if (targetUserCache is not null && ReferenceEquals(CurrentUserCache, targetUserCache))
                {
                    MergeDriveListLocked(CurrentUserCache, cachedDrives);
                    _dirtyDriveListUsers.Add(CurrentUserCache.UserId);
                    merged = true;
                }
            }

            if (merged)
            {
                await WriteGraphCacheAsync().ConfigureAwait(false);
            }

            return cachedDrives.ToList();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await UpdateDriveCacheAsync().ConfigureAwait(false);
                await WriteGraphCacheAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Background drive cache update failed: {ex.Message}");
            }
        });

        return cachedDrives;
    }

    public async Task<List<CachedDrive>> GetDrivesFromGraphAsync()
    {
        DriveItem? rootDrive = await _graph.GetUserRootDriveAsync().ConfigureAwait(false);
        if (rootDrive is null
            || string.IsNullOrEmpty(rootDrive.Id)
            || string.IsNullOrEmpty(rootDrive.ParentReference?.DriveId))
        {
            throw new InvalidOperationException("Failed to retrieve the user's OneDrive root drive.");
        }

        List<DriveItem> localDriveList = [rootDrive];

        IReadOnlyList<DriveItem> sharedDrivesCollection = await _graph.GetSharedDrivesAsync().ConfigureAwait(false);
        foreach (DriveItem drive in sharedDrivesCollection)
        {
            if (drive.Folder is not null)
            {
                localDriveList.Add(drive);
            }
        }

        List<CachedDrive> newlyCachedDrives = new();
        foreach (DriveItem graphDrive in localDriveList)
        {
            CachedDrive driveToAdd = new()
            {
                Id = graphDrive.Id ?? string.Empty,
                ChildrenCount = graphDrive.Folder?.ChildCount
            };

            if (graphDrive.RemoteItem is null)
            {
                driveToAdd.DriveName = "Your Drive";
                driveToAdd.DriveId = graphDrive.ParentReference?.DriveId ?? string.Empty;
                driveToAdd.IsSharedFolder = false;
            }
            else
            {
                driveToAdd.DriveName = graphDrive.Name ?? string.Empty;
                driveToAdd.DriveId = graphDrive.RemoteItem.ParentReference?.DriveId ?? string.Empty;
                driveToAdd.IsSharedFolder = true;
            }

            newlyCachedDrives.Add(driveToAdd);
        }

        return newlyCachedDrives;
    }

    public async Task UpdateDriveCacheAsync()
    {
        OneDriveCache? targetUserCache;
        lock (_cacheLock)
        {
            targetUserCache = CurrentUserCache;
        }

        if (targetUserCache is null)
        {
            return;
        }

        List<CachedDrive> updatedDrives = await GetDrivesFromGraphAsync().ConfigureAwait(false);

        lock (_cacheLock)
        {
            if (!ReferenceEquals(CurrentUserCache, targetUserCache))
            {
                return;
            }

            MergeDriveListLocked(CurrentUserCache, updatedDrives);
            _dirtyDriveListUsers.Add(CurrentUserCache.UserId);
        }
    }

    public async Task<List<CachedDriveItem>?> GetCachedChildrenFromDriveAsync(string selectedDriveId, string itemId)
    {
        try
        {
            CachedDrive? driveToSearch;
            List<CachedDriveItem> cachedChildren;

            lock (_cacheLock)
            {
                driveToSearch = CurrentUserCache?.Drives.FirstOrDefault(
                    drive => drive.DriveId.Equals(selectedDriveId, StringComparison.Ordinal)
                             && drive.Id.Equals(itemId, StringComparison.Ordinal));
                if (driveToSearch is null)
                {
                    return null;
                }

                cachedChildren = driveToSearch.ItemList
                    .Where(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal))
                    .ToList();
            }

            if (cachedChildren.Count == 0)
            {
                List<CachedDriveItem>? freshItems = await GetDriveChildrenFromGraphAsync(selectedDriveId, itemId).ConfigureAwait(false);
                if (freshItems is null)
                {
                    return null;
                }

                lock (_cacheLock)
                {
                    CachedDrive? currentDrive = CurrentUserCache?.Drives.FirstOrDefault(
                        drive => drive.DriveId.Equals(selectedDriveId, StringComparison.Ordinal)
                                 && drive.Id.Equals(itemId, StringComparison.Ordinal));
                    if (currentDrive is not null && CurrentUserCache is not null)
                    {
                        currentDrive.ItemList.RemoveAll(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal));
                        currentDrive.ItemList.AddRange(freshItems);
                        _dirtyParentFolders.Add(new DirtyFolderKey(CurrentUserCache.UserId, selectedDriveId, itemId, itemId));
                    }
                }

                await WriteGraphCacheAsync().ConfigureAwait(false);
                return freshItems.ToList();
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    if (await UpdateDriveChildrenCacheAsync(selectedDriveId, itemId).ConfigureAwait(false))
                    {
                        await WriteGraphCacheAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Background drive children cache update failed: {ex.Message}");
                }
            });

            return cachedChildren;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public async Task<List<CachedDriveItem>?> GetDriveChildrenFromGraphAsync(string selectedDriveId, string itemId)
    {
        IReadOnlyList<DriveItem>? items = await _graph.GetChildrenOfItemAsync(selectedDriveId, itemId).ConfigureAwait(false);
        if (items is null)
        {
            return null;
        }

        List<CachedDriveItem> driveChildren = new();
        foreach (DriveItem graphDriveItem in items)
        {
            CachedDriveItem? convertedItem = ConvertGraphItem(graphDriveItem);
            if (convertedItem is not null)
            {
                convertedItem.ParentItemId = itemId;
                driveChildren.Add(convertedItem);
            }
        }

        return driveChildren;
    }

    public async Task<bool> UpdateDriveChildrenCacheAsync(string selectedDriveId, string itemId)
    {
        List<CachedDriveItem>? newlyFetchedItems = await GetDriveChildrenFromGraphAsync(selectedDriveId, itemId).ConfigureAwait(false);
        if (newlyFetchedItems is null)
        {
            return false;
        }

        lock (_cacheLock)
        {
            CachedDrive? drive = CurrentUserCache?.Drives.FirstOrDefault(
                d => d.DriveId.Equals(selectedDriveId, StringComparison.Ordinal)
                     && d.Id.Equals(itemId, StringComparison.Ordinal));
            if (drive is null || CurrentUserCache is null)
            {
                return false;
            }

            drive.ItemList.RemoveAll(currentItem => currentItem.ParentItemId.Equals(itemId, StringComparison.Ordinal));
            drive.ItemList.AddRange(newlyFetchedItems);
            _dirtyParentFolders.Add(new DirtyFolderKey(CurrentUserCache.UserId, selectedDriveId, itemId, itemId));
            return true;
        }
    }

    public async Task<List<CachedDriveItem>?> GetCachedChildrenFromItemAsync(CachedDrive selectedDrive, string itemId)
    {
        List<CachedDriveItem> childrenFromItem;
        lock (_cacheLock)
        {
            CachedDrive? drive = CurrentUserCache?.Drives.FirstOrDefault(
                d => d.DriveId.Equals(selectedDrive.DriveId, StringComparison.Ordinal)
                     && d.Id.Equals(selectedDrive.Id, StringComparison.Ordinal));
            childrenFromItem = drive is null
                ? new List<CachedDriveItem>()
                : drive.ItemList.Where(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal)).ToList();
        }

        if (childrenFromItem.Count == 0)
        {
            List<CachedDriveItem>? freshItems = await GetItemChildrenFromGraphAsync(selectedDrive.DriveId, itemId).ConfigureAwait(false);
            if (freshItems is null)
            {
                return null;
            }

            lock (_cacheLock)
            {
                CachedDrive? drive = CurrentUserCache?.Drives.FirstOrDefault(
                    d => d.DriveId.Equals(selectedDrive.DriveId, StringComparison.Ordinal)
                         && d.Id.Equals(selectedDrive.Id, StringComparison.Ordinal));
                if (drive is not null && CurrentUserCache is not null)
                {
                    drive.ItemList.RemoveAll(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal));
                    drive.ItemList.AddRange(freshItems);
                    _dirtyParentFolders.Add(new DirtyFolderKey(CurrentUserCache.UserId, selectedDrive.DriveId, selectedDrive.Id, itemId));
                }
            }

            await WriteGraphCacheAsync().ConfigureAwait(false);
            return freshItems.ToList();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (await UpdateItemChildrenCacheAsync(selectedDrive.DriveId, selectedDrive.Id, itemId).ConfigureAwait(false))
                {
                    await WriteGraphCacheAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Background item children cache update failed: {ex.Message}");
            }
        });

        return childrenFromItem;
    }

    public async Task<List<CachedDriveItem>?> GetItemChildrenFromGraphAsync(string driveId, string itemId)
    {
        IReadOnlyList<DriveItem>? items = await _graph.GetChildrenOfItemAsync(driveId, itemId).ConfigureAwait(false);
        if (items is null)
        {
            return null;
        }

        List<CachedDriveItem> childrenFromItem = new();
        foreach (DriveItem graphItem in items)
        {
            CachedDriveItem? convertedItem = ConvertGraphItem(graphItem);
            if (convertedItem is not null)
            {
                convertedItem.ParentItemId = graphItem.ParentReference?.Id ?? itemId;
                childrenFromItem.Add(convertedItem);
            }
        }

        return childrenFromItem;
    }

    public async Task<bool> UpdateItemChildrenCacheAsync(string driveId, string driveItemId, string itemId)
    {
        List<CachedDriveItem>? itemsFromGraph = await GetItemChildrenFromGraphAsync(driveId, itemId).ConfigureAwait(false);
        if (itemsFromGraph is null)
        {
            return false;
        }

        lock (_cacheLock)
        {
            CachedDrive? drive = CurrentUserCache?.Drives.FirstOrDefault(
                d => d.DriveId.Equals(driveId, StringComparison.Ordinal)
                     && d.Id.Equals(driveItemId, StringComparison.Ordinal));
            if (drive is null || CurrentUserCache is null)
            {
                return false;
            }

            drive.ItemList.RemoveAll(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal));
            drive.ItemList.AddRange(itemsFromGraph);
            _dirtyParentFolders.Add(new DirtyFolderKey(CurrentUserCache.UserId, driveId, driveItemId, itemId));
            return true;
        }
    }

    /// <summary>
    /// Converts a Graph <see cref="DriveItem"/> to a <see cref="CachedDriveItem"/>,
    /// keeping only folders and playable audio/video files (including .mkv workaround).
    /// </summary>
    public CachedDriveItem? ConvertGraphItem(DriveItem graphItem)
    {
        if (graphItem.Folder is null && graphItem.File is null)
        {
            return null;
        }

        if (graphItem.File is not null)
        {
            string mimeType = graphItem.File.MimeType ?? string.Empty;
            string extension = Path.GetExtension(graphItem.Name ?? string.Empty);
            bool isSupportedMedia = mimeType.Contains("video", StringComparison.OrdinalIgnoreCase)
                                    || mimeType.Contains("audio", StringComparison.OrdinalIgnoreCase)
                                    || extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase);
            if (!isSupportedMedia)
            {
                return null;
            }
        }

        CachedDriveItem convertedItem = new()
        {
            ItemId = graphItem.Id ?? string.Empty,
            IsFolder = graphItem.Folder is not null,
            Name = graphItem.Name ?? string.Empty,
            Size = graphItem.Size ?? 0
        };

        if (convertedItem.IsFolder)
        {
            convertedItem.ChildCount = graphItem.Folder?.ChildCount;
        }
        else
        {
            convertedItem.MimeType = graphItem.File?.MimeType;
        }

        return convertedItem;
    }

    public List<CachedDriveItem>? GetDriveOrItemsWithParentId(CachedDrive selectedDriveFolder, string parentId)
    {
        lock (_cacheLock)
        {
            CachedDrive? currentDrive = CurrentUserCache?.Drives.FirstOrDefault(
                d => selectedDriveFolder.DriveId.Equals(d.DriveId, StringComparison.Ordinal)
                     && selectedDriveFolder.Id.Equals(d.Id, StringComparison.Ordinal));
            if (currentDrive is null)
            {
                return null;
            }

            return currentDrive.ItemList
                .Where(item => item.ParentItemId.Equals(parentId, StringComparison.Ordinal))
                .ToList();
        }
    }

    public bool IsParentChildOfDrive(CachedDrive selectedDriveFolder, string parentId)
    {
        if (!selectedDriveFolder.Id.Equals(parentId, StringComparison.Ordinal))
        {
            return false;
        }

        lock (_cacheLock)
        {
            return CurrentUserCache?.Drives.Any(
                d => selectedDriveFolder.DriveId.Equals(d.DriveId, StringComparison.Ordinal)
                     && selectedDriveFolder.Id.Equals(d.Id, StringComparison.Ordinal)) ?? false;
        }
    }

    public CachedDriveItem? GetParentItemByParentItemId(CachedDrive selectedDriveFolder, string parentId)
    {
        lock (_cacheLock)
        {
            CachedDrive? currentDrive = CurrentUserCache?.Drives.FirstOrDefault(
                d => d.DriveId.Equals(selectedDriveFolder.DriveId, StringComparison.Ordinal)
                     && d.Id.Equals(selectedDriveFolder.Id, StringComparison.Ordinal));
            return currentDrive?.ItemList.FirstOrDefault(
                item => item.ItemId.Equals(parentId, StringComparison.Ordinal));
        }
    }

    public List<CachedDriveItem>? FilterPlayableMedia(List<CachedDriveItem>? unfilteredList)
    {
        if (unfilteredList is null)
        {
            return null;
        }

        return unfilteredList.Where(item => !item.IsFolder).ToList();
    }
}
