using System.Diagnostics;
using Microsoft.Graph;
using Newtonsoft.Json;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

public class CacheHelper
{
    private const string CacheFileName = "graphcache.json";

    private readonly IGraphService _graph;
    private readonly IGraphAuthService _auth;
    private readonly JsonHandler _jsonHandler;
    private readonly object _cacheLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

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
            List<OneDriveCache>? deserialized = JsonConvert.DeserializeObject<List<OneDriveCache>>(jsonGraphCache);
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
        try
        {
            string jsonToWrite;
            lock (_cacheLock)
            {
                if (Cache.Count == 0)
                {
                    return;
                }

                jsonToWrite = JsonConvert.SerializeObject(Cache, Formatting.None);
            }

            await _jsonHandler.WriteJsonAsync(jsonToWrite, CacheFileName).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"Failed to persist {CacheFileName}: {ex.Message}");
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<List<CachedDrive>> GetDrivesAsync()
    {
        List<CachedDrive>? cachedDrives = null;
        lock (_cacheLock)
        {
            if (CurrentUserCache is not null && CurrentUserCache.Drives.Count != 0)
            {
                cachedDrives = CurrentUserCache.Drives.ToList();
            }
        }

        if (cachedDrives is null)
        {
            cachedDrives = await GetDrivesFromGraphAsync().ConfigureAwait(false);
            lock (_cacheLock)
            {
                if (CurrentUserCache is not null)
                {
                    CurrentUserCache.Drives = cachedDrives;
                }
            }

            await WriteGraphCacheAsync().ConfigureAwait(false);
            return cachedDrives;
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
        List<DriveItem> localDriveList = new()
        {
            await _graph.GetUserRootDriveAsync().ConfigureAwait(false)
        };

        IDriveSharedWithMeCollectionPage sharedDrivesCollection = await _graph.GetSharedDrivesAsync().ConfigureAwait(false);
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
        List<CachedDrive> updatedDrives = await GetDrivesFromGraphAsync().ConfigureAwait(false);
        Dictionary<string, List<CachedDriveItem>> drivesCombinedWithItems = new();

        lock (_cacheLock)
        {
            if (CurrentUserCache is null)
            {
                return;
            }

            foreach (CachedDrive currentDrive in CurrentUserCache.Drives)
            {
                string key = currentDrive.DriveId + currentDrive.Id;
                drivesCombinedWithItems[key] = currentDrive.ItemList;
            }

            foreach (CachedDrive currentUpdatedDrive in updatedDrives)
            {
                string key = currentUpdatedDrive.DriveId + currentUpdatedDrive.Id;
                if (drivesCombinedWithItems.TryGetValue(key, out List<CachedDriveItem>? listToRestore))
                {
                    currentUpdatedDrive.ItemList = listToRestore;
                }
            }

            CurrentUserCache.Drives = updatedDrives;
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
                    if (currentDrive is not null)
                    {
                        currentDrive.ItemList.RemoveAll(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal));
                        currentDrive.ItemList.AddRange(freshItems);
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
        IDriveItemChildrenCollectionPage? page = await _graph.GetChildrenOfItemAsync(selectedDriveId, itemId).ConfigureAwait(false);
        if (page is null)
        {
            return null;
        }

        List<CachedDriveItem> driveChildren = new();
        foreach (DriveItem graphDriveItem in page)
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
            if (drive is null)
            {
                return false;
            }

            drive.ItemList.RemoveAll(currentItem => currentItem.ParentItemId.Equals(itemId, StringComparison.Ordinal));
            drive.ItemList.AddRange(newlyFetchedItems);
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
                if (drive is not null)
                {
                    drive.ItemList.RemoveAll(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal));
                    drive.ItemList.AddRange(freshItems);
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
        IDriveItemChildrenCollectionPage? page = await _graph.GetChildrenOfItemAsync(driveId, itemId).ConfigureAwait(false);
        if (page is null)
        {
            return null;
        }

        List<CachedDriveItem> childrenFromItem = new();
        foreach (DriveItem graphItem in page)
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
            if (drive is null)
            {
                return false;
            }

            drive.ItemList.RemoveAll(item => item.ParentItemId.Equals(itemId, StringComparison.Ordinal));
            drive.ItemList.AddRange(itemsFromGraph);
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
