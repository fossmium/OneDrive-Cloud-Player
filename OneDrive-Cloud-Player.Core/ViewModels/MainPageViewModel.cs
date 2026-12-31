using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class MainPageViewModel : ObservableObject, IDisposable
{
    private readonly IGraphService _graph;
    private readonly IGraphAuthService _authService;
    private readonly IOneDriveCacheService _cacheService;
    private readonly IMediaSessionState _mediaSessionState;
    private readonly INavigationService _navigationService;
    private readonly IUiDispatcher _dispatcher;

    private readonly Stack<CachedDriveItem> _folderStack = new();

    private bool _hasLoaded;
    private bool _isPageActive;
    private bool _disposed;
    private bool _suppressDriveSelectionLoad;
    private long _explorerRequestVersion;
    private long _sessionVersion;
    private List<CachedDrive>? _driveList;
    private List<CachedDriveItem>? _explorerItemsList;
    private CachedDrive? _selectedDriveFolder;
    private CachedDriveItem? _selectedExplorerItem;
    private bool _isReloadButtonEnabled = true;
    private string? _currentUsername;
    private byte[]? _profileImageBytes;
    private CachedDriveItem? _parentItem;

    public IAsyncRelayCommand GetDrivesCommand { get; }
    public IAsyncRelayCommand GetChildrenFomItemCommand { get; }
    public IAsyncRelayCommand GetChildrenFomDriveCommand { get; }
    public IAsyncRelayCommand ReloadCommand { get; }
    public IAsyncRelayCommand LogoutCommand { get; }
    public IAsyncRelayCommand ToParentFolderCommand { get; }
    public IRelayCommand ToSettingsPageCommand { get; }

    public List<CachedDrive>? DriveList
    {
        get => _driveList;
        set => SetProperty(ref _driveList, value);
    }

    public List<CachedDriveItem>? ExplorerItemsList
    {
        get => _explorerItemsList;
        set => SetProperty(ref _explorerItemsList, value);
    }

    public CachedDrive? SelectedDriveFolder
    {
        get => _selectedDriveFolder;
        set
        {
            bool changed = SetProperty(ref _selectedDriveFolder, value);
            if (!changed || _suppressDriveSelectionLoad)
                return;

            _ = LoadChildrenFromDriveAsync();
        }
    }

    public CachedDriveItem? SelectedExplorerItem
    {
        get => _selectedExplorerItem;
        set => SetProperty(ref _selectedExplorerItem, value);
    }

    public bool IsReloadButtonEnabled
    {
        get => _isReloadButtonEnabled;
        set
        {
            if (SetProperty(ref _isReloadButtonEnabled, value))
            {
                ReloadCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? CurrentUsername
    {
        get => _currentUsername;
        set => SetProperty(ref _currentUsername, value);
    }

    public byte[]? ProfileImageBytes
    {
        get => _profileImageBytes;
        set => SetProperty(ref _profileImageBytes, value);
    }

    private string? SelectedDriveId { get; set; }

    public CachedDriveItem? ParentItem
    {
        get => _parentItem;
        set => SetProperty(ref _parentItem, value);
    }

    public MainPageViewModel(
        IGraphService graph,
        IGraphAuthService authService,
        IOneDriveCacheService cacheService,
        IMediaSessionState mediaSessionState,
        INavigationService navigationService,
        IUiDispatcher dispatcher)
    {
        _graph = graph;
        _authService = authService;
        _cacheService = cacheService;
        _mediaSessionState = mediaSessionState;
        _navigationService = navigationService;
        _dispatcher = dispatcher;

        _cacheService.DrivesRefreshed += OnDrivesRefreshed;
        _cacheService.FolderRefreshed += OnFolderRefreshed;
        _cacheService.CacheCleared += OnCacheCleared;

        GetDrivesCommand = new AsyncRelayCommand(GetDrivesAsync);
        GetChildrenFomItemCommand = new AsyncRelayCommand(GetChildrenFromItemAsync);
        GetChildrenFomDriveCommand = new AsyncRelayCommand(LoadChildrenFromDriveAsync);
        ReloadCommand = new AsyncRelayCommand(ReloadCacheAsync, () => IsReloadButtonEnabled);
        LogoutCommand = new AsyncRelayCommand(LogoutAsync);
        ToParentFolderCommand = new AsyncRelayCommand(ToParentFolderAsync);
        ToSettingsPageCommand = new RelayCommand(ToSettingsPage);
    }

    public void SetPageActive(bool isActive)
    {
        _isPageActive = isActive;
    }

    public async Task EnsureLoadedAsync()
    {
        if (_hasLoaded)
        {
            return;
        }

        _hasLoaded = true;
        await Task.WhenAll(LoadUserInformationAsync(), GetDrivesAsync());
    }

    public async Task LoadUserInformationAsync()
    {
        try
        {
            User? user = await _graph.GetOneDriveUserInformationAsync();
            string? displayName = !string.IsNullOrWhiteSpace(user?.GivenName) ? user.GivenName : user?.DisplayName;
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                _dispatcher.Enqueue(() => CurrentUsername = "Hi, " + displayName);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load user profile info: {ex.Message}");
        }

        try
        {
            await using Stream? photoStream = await _graph.GetOneDriveOwnerPhotoAsync();
            if (photoStream is null)
            {
                return;
            }

            using MemoryStream ms = new();
            await photoStream.CopyToAsync(ms);
            byte[] bytes = ms.ToArray();
            _dispatcher.Enqueue(() => ProfileImageBytes = bytes);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load user profile photo: {ex.Message}");
        }
    }

    private async Task ReloadCacheAsync()
    {
        Debug.WriteLine(" + Reloading drives and active folder.");
        IsReloadButtonEnabled = false;
        try
        {
            long sessionVersion = Volatile.Read(ref _sessionVersion);
            long reloadVersion = Interlocked.Increment(ref _explorerRequestVersion);
            CachedDrive? previousDrive = SelectedDriveFolder;
            CachedDriveItem[] previousStack = _folderStack.Reverse().ToArray();
            string? previousFolderId = ParentItem?.ItemId ?? previousDrive?.Id;

            IReadOnlyList<CachedDrive> refreshedDrives = await _cacheService.RefreshDrivesAsync();
            CachedDrive? matchedDrive = previousDrive is null
                ? null
                : refreshedDrives.FirstOrDefault(drive => IsSameDrive(drive, previousDrive));

            IReadOnlyList<CachedDriveItem>? refreshedItems = null;
            CachedDriveItem[] targetStack = previousStack;

            if (matchedDrive is not null && !string.IsNullOrEmpty(previousFolderId))
            {
                refreshedItems = await _cacheService.RefreshFolderItemsAsync(matchedDrive, previousFolderId);

                // If the currently open subfolder was deleted on OneDrive, fall back to the drive root.
                if (refreshedItems is null && !string.Equals(previousFolderId, matchedDrive.Id, StringComparison.Ordinal))
                {
                    IReadOnlyList<CachedDriveItem>? rootFallbackItems =
                        await _cacheService.RefreshFolderItemsAsync(matchedDrive, matchedDrive.Id);
                    if (rootFallbackItems is not null)
                    {
                        refreshedItems = rootFallbackItems;
                        targetStack = Array.Empty<CachedDriveItem>();
                    }
                }
            }

            await _dispatcher.EnqueueAsync(() =>
            {
                if (_disposed)
                    return;

                if (Volatile.Read(ref _sessionVersion) != sessionVersion)
                    return;

                List<CachedDrive> driveListCopy = refreshedDrives.ToList();
                bool userNavigatedDuringReload = Volatile.Read(ref _explorerRequestVersion) != reloadVersion;

                if (userNavigatedDuringReload)
                {
                    CachedDrive? currentSelection = SelectedDriveFolder;
                    CachedDrive? currentMatch = currentSelection is null
                        ? null
                        : driveListCopy.FirstOrDefault(drive => IsSameDrive(drive, currentSelection));
                    ReplaceDrivesWithoutReloadingSelection(driveListCopy, currentMatch);
                    if (currentSelection is not null && currentMatch is null)
                    {
                        ClearExplorerStateLocked();
                    }

                    return;
                }

                ReplaceDrivesWithoutReloadingSelection(driveListCopy, matchedDrive);

                if (matchedDrive is null)
                {
                    ClearExplorerStateLocked();
                    return;
                }

                RestoreFolderStack(targetStack);
                SelectedDriveId = matchedDrive.DriveId;
                if (refreshedItems is not null)
                {
                    ApplyExplorerItems(refreshedItems);
                }
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to reload drives: {ex.Message}");
        }
        finally
        {
            _dispatcher.Enqueue(() =>
            {
                if (!_disposed)
                {
                    IsReloadButtonEnabled = true;
                }
            });
        }
    }

    private async Task LogoutAsync()
    {
        Interlocked.Increment(ref _sessionVersion);
        Interlocked.Increment(ref _explorerRequestVersion);
        await _authService.SignOutAsync();
        _cacheService.ResetSession();
        ReplaceDrivesWithoutReloadingSelection(null, null);
        ClearExplorerStateLocked();
        _hasLoaded = false;
        _navigationService.Navigate(AppPage.Login);
    }

    public async Task GetDrivesAsync()
    {
        long sessionVersion = Volatile.Read(ref _sessionVersion);
        try
        {
            IReadOnlyList<CachedDrive> localDriveList = await _cacheService.GetDrivesAsync();
            _dispatcher.Enqueue(() =>
            {
                if (_disposed)
                    return;

                if (Volatile.Read(ref _sessionVersion) != sessionVersion)
                    return;

                DriveList = localDriveList.ToList();
            });
            Debug.WriteLine(" + Retrieved drives.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to retrieve drives: {ex.Message}");
        }
    }

    public async Task LoadChildrenFromDriveAsync()
    {
        long requestVersion = Interlocked.Increment(ref _explorerRequestVersion);
        _folderStack.Clear();
        ParentItem = null;
        SelectedExplorerItem = null;

        CachedDrive? requestedDrive = SelectedDriveFolder;
        if (requestedDrive is null)
        {
            SelectedDriveId = null;
            ExplorerItemsList = null;
            _mediaSessionState.SetCurrentFolderItems(null);
            return;
        }

        SelectedDriveId = null;
        ExplorerItemsList = null;
        _mediaSessionState.SetCurrentFolderItems(null);

        IReadOnlyList<CachedDriveItem>? driveItems = await _cacheService.GetFolderItemsAsync(
            requestedDrive,
            requestedDrive.Id);
        if (driveItems is null || IsStaleExplorerRequest(requestVersion, requestedDrive))
        {
            return;
        }

        Debug.WriteLine(" + Loaded children from selected Drive.");
        SelectedDriveId = requestedDrive.DriveId;
        ParentItem = null;
        ExplorerItemsList = driveItems.ToList();
        _mediaSessionState.SetCurrentFolderItems(driveItems);
    }

    public async Task GetChildrenFromItemAsync()
    {
        CachedDriveItem? selectedItem = SelectedExplorerItem;
        CachedDrive? requestedDrive = SelectedDriveFolder;
        if (selectedItem is null || requestedDrive is null)
        {
            return;
        }

        if (selectedItem.IsFolder)
        {
            long requestVersion = Interlocked.Increment(ref _explorerRequestVersion);
            IReadOnlyList<CachedDriveItem>? driveItems = await _cacheService.GetFolderItemsAsync(
                requestedDrive,
                selectedItem.ItemId);
            if (driveItems is null || IsStaleExplorerRequest(requestVersion, requestedDrive))
            {
                return;
            }

            _folderStack.Push(selectedItem);
            SelectedDriveId = requestedDrive.DriveId;
            ParentItem = selectedItem;
            SelectedExplorerItem = null;
            Debug.WriteLine(" + Loaded folder.");

            ExplorerItemsList = driveItems.ToList();
            _mediaSessionState.SetCurrentFolderItems(driveItems);
        }
        else
        {
            OpenItemWithVideoPlayer(selectedItem);
        }
    }

    public async Task ToParentFolderAsync()
    {
        CachedDrive? requestedDrive = SelectedDriveFolder;
        if (requestedDrive is null || _folderStack.Count == 0)
        {
            return;
        }

        long requestVersion = Interlocked.Increment(ref _explorerRequestVersion);
        CachedDriveItem[] remainingStack = _folderStack.Skip(1).Reverse().ToArray();
        CachedDriveItem? targetParent = remainingStack.Length > 0 ? remainingStack[^1] : null;
        string targetFolderId = targetParent?.ItemId ?? requestedDrive.Id;

        IReadOnlyList<CachedDriveItem>? parentItems = await _cacheService.GetFolderItemsAsync(
            requestedDrive,
            targetFolderId);
        if (parentItems is null || IsStaleExplorerRequest(requestVersion, requestedDrive))
        {
            return;
        }

        RestoreFolderStack(remainingStack);
        SelectedDriveId = requestedDrive.DriveId;
        SelectedExplorerItem = null;
        ExplorerItemsList = parentItems.ToList();
        _mediaSessionState.SetCurrentFolderItems(parentItems);
    }

    private void OnDrivesRefreshed(object? sender, DrivesRefreshedEventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            List<CachedDrive> refreshedList = e.Drives.ToList();
            CachedDrive? currentDrive = SelectedDriveFolder;
            CachedDrive? matchedDrive = currentDrive is null
                ? null
                : refreshedList.FirstOrDefault(drive => IsSameDrive(drive, currentDrive));

            ReplaceDrivesWithoutReloadingSelection(refreshedList, matchedDrive);

            if (currentDrive is not null && matchedDrive is null)
            {
                Interlocked.Increment(ref _explorerRequestVersion);
                ClearExplorerStateLocked();
            }
        });
    }

    private void OnFolderRefreshed(object? sender, FolderRefreshedEventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (_disposed || SelectedDriveFolder is null)
            {
                return;
            }

            if (DriveKey.FromDrive(SelectedDriveFolder) != e.DriveKey)
            {
                return;
            }

            string currentFolderId = ParentItem?.ItemId ?? SelectedDriveFolder.Id;
            if (!string.Equals(currentFolderId, e.FolderItemId, StringComparison.Ordinal))
            {
                return;
            }

            ApplyExplorerItems(e.Items);
        });
    }

    private void OnCacheCleared(object? sender, EventArgs e)
    {
        _dispatcher.Enqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            Interlocked.Increment(ref _sessionVersion);
            Interlocked.Increment(ref _explorerRequestVersion);
            _hasLoaded = false;
            ReplaceDrivesWithoutReloadingSelection(null, null);
            ClearExplorerStateLocked();

            if (_isPageActive)
            {
                _ = EnsureLoadedAsync();
            }
        });
    }

    private void ReplaceDrivesWithoutReloadingSelection(List<CachedDrive>? drives, CachedDrive? selectedDrive)
    {
        _suppressDriveSelectionLoad = true;
        try
        {
            DriveList = drives;
            SelectedDriveFolder = selectedDrive;
        }
        finally
        {
            _suppressDriveSelectionLoad = false;
        }
    }

    private void RestoreFolderStack(CachedDriveItem[] bottomToTop)
    {
        _folderStack.Clear();
        foreach (CachedDriveItem folder in bottomToTop)
        {
            _folderStack.Push(folder);
        }

        ParentItem = _folderStack.Count > 0 ? _folderStack.Peek() : null;
    }

    private void ClearExplorerStateLocked()
    {
        _folderStack.Clear();
        ParentItem = null;
        SelectedDriveId = null;
        SelectedExplorerItem = null;
        ExplorerItemsList = null;
        _mediaSessionState.SetCurrentFolderItems(null);
    }

    private void ApplyExplorerItems(IReadOnlyList<CachedDriveItem> items)
    {
        string? previouslySelectedItemId = SelectedExplorerItem?.ItemId;
        List<CachedDriveItem> listCopy = items.ToList();
        ExplorerItemsList = listCopy;
        _mediaSessionState.SetCurrentFolderItems(listCopy);

        if (!string.IsNullOrEmpty(previouslySelectedItemId))
        {
            SelectedExplorerItem = listCopy.FirstOrDefault(
                item => string.Equals(item.ItemId, previouslySelectedItemId, StringComparison.Ordinal));
        }
    }

    private bool IsStaleExplorerRequest(long requestVersion, CachedDrive requestedDrive)
    {
        if (Volatile.Read(ref _explorerRequestVersion) != requestVersion)
            return true;

        return !IsSameDrive(SelectedDriveFolder, requestedDrive);
    }

    private static bool IsSameDrive(CachedDrive? left, CachedDrive? right)
    {
        if (left is null || right is null)
            return false;

        return DriveKey.FromDrive(left) == DriveKey.FromDrive(right);
    }

    private void OpenItemWithVideoPlayer(CachedDriveItem selectedExplorerItem)
    {
        if (string.IsNullOrEmpty(SelectedDriveId))
        {
            return;
        }

        MediaWrapper mediaWrapper = new(selectedExplorerItem, SelectedDriveId);
        _navigationService.Navigate(AppPage.VideoPlayer, mediaWrapper);
    }

    private void ToSettingsPage()
    {
        _navigationService.Navigate(AppPage.Settings);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cacheService.DrivesRefreshed -= OnDrivesRefreshed;
        _cacheService.FolderRefreshed -= OnFolderRefreshed;
        _cacheService.CacheCleared -= OnCacheCleared;
        GC.SuppressFinalize(this);
    }
}
