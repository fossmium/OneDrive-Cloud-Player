using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;
using OneDrive_Cloud_Player.Core.Services;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class MainPageViewModel : ObservableObject
{
    private readonly IGraphService _graph;
    private readonly IGraphAuthService _authService;
    private readonly CacheHelper _cacheHelper;
    private readonly IMediaSessionState _mediaSessionState;
    private readonly INavigationService _navigationService;
    private readonly IUiDispatcher _dispatcher;

    private bool _hasLoaded;
    private long _explorerRequestVersion;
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
    public IRelayCommand ToParentFolderCommand { get; }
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
            if (SetProperty(ref _selectedDriveFolder, value))
            {
                _ = LoadChildrenFromDriveAsync();
            }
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
        CacheHelper cacheHelper,
        IMediaSessionState mediaSessionState,
        INavigationService navigationService,
        IUiDispatcher dispatcher)
    {
        _graph = graph;
        _authService = authService;
        _cacheHelper = cacheHelper;
        _mediaSessionState = mediaSessionState;
        _navigationService = navigationService;
        _dispatcher = dispatcher;

        GetDrivesCommand = new AsyncRelayCommand(GetDrivesAsync);
        GetChildrenFomItemCommand = new AsyncRelayCommand(GetChildrenFromItemAsync);
        GetChildrenFomDriveCommand = new AsyncRelayCommand(LoadChildrenFromDriveAsync);
        ReloadCommand = new AsyncRelayCommand(ReloadCacheAsync, () => IsReloadButtonEnabled);
        LogoutCommand = new AsyncRelayCommand(LogoutAsync);
        ToParentFolderCommand = new RelayCommand(ToParentFolder);
        ToSettingsPageCommand = new RelayCommand(ToSettingsPage);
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
        Debug.WriteLine(" + Reloading drives.");
        IsReloadButtonEnabled = false;
        try
        {
            await Task.Run(async () =>
            {
                await _cacheHelper.UpdateDriveCacheAsync().ConfigureAwait(false);
                await _cacheHelper.WriteGraphCacheAsync().ConfigureAwait(false);
            });

            await _dispatcher.EnqueueAsync(() =>
            {
                Interlocked.Increment(ref _explorerRequestVersion);
                DriveList = _cacheHelper.CurrentUserCache?.Drives.ToList();
                ParentItem = null;
                SelectedDriveId = null;
                ExplorerItemsList = null;
                _mediaSessionState.SetCurrentFolderItems(null);
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to reload drives: {ex.Message}");
        }
        finally
        {
            _dispatcher.Enqueue(() => IsReloadButtonEnabled = true);
        }
    }

    private async Task LogoutAsync()
    {
        Interlocked.Increment(ref _explorerRequestVersion);
        await _authService.SignOutAsync();
        _cacheHelper.ResetCache();
        ParentItem = null;
        SelectedDriveId = null;
        ExplorerItemsList = null;
        _mediaSessionState.SetCurrentFolderItems(null);
        _hasLoaded = false;
        _navigationService.Navigate(AppPage.Login);
    }

    public async Task GetDrivesAsync()
    {
        try
        {
            List<CachedDrive> localDriveList = await _cacheHelper.GetDrivesAsync();
            _dispatcher.Enqueue(() => DriveList = localDriveList);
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
        ParentItem = null;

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

        List<CachedDriveItem>? driveItems = await _cacheHelper.GetCachedChildrenFromDriveAsync(
            requestedDrive.DriveId,
            requestedDrive.Id);
        if (driveItems is null || IsStaleExplorerRequest(requestVersion, requestedDrive))
        {
            return;
        }

        Debug.WriteLine(" + Loaded children from selected Drive.");
        SelectedDriveId = requestedDrive.DriveId;
        ParentItem = null;
        ExplorerItemsList = driveItems;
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
            List<CachedDriveItem>? driveItems = await _cacheHelper.GetCachedChildrenFromItemAsync(
                requestedDrive,
                selectedItem.ItemId);
            if (driveItems is null || IsStaleExplorerRequest(requestVersion, requestedDrive))
            {
                return;
            }

            SelectedDriveId = requestedDrive.DriveId;
            ParentItem = selectedItem;
            Debug.WriteLine(" + Loaded folder.");

            ExplorerItemsList = driveItems;
            _mediaSessionState.SetCurrentFolderItems(driveItems);
        }
        else
        {
            OpenItemWithVideoPlayer(selectedItem);
        }
    }

    private bool IsStaleExplorerRequest(long requestVersion, CachedDrive requestedDrive)
        => Volatile.Read(ref _explorerRequestVersion) != requestVersion
           || !IsSameDrive(SelectedDriveFolder, requestedDrive);

    private static bool IsSameDrive(CachedDrive? left, CachedDrive? right)
        => left is not null
           && right is not null
           && string.Equals(left.DriveId, right.DriveId, StringComparison.Ordinal)
           && string.Equals(left.Id, right.Id, StringComparison.Ordinal);

    private void OpenItemWithVideoPlayer(CachedDriveItem selectedExplorerItem)
    {
        if (string.IsNullOrEmpty(SelectedDriveId))
        {
            return;
        }

        MediaWrapper mediaWrapper = new(selectedExplorerItem, SelectedDriveId);
        _navigationService.Navigate(AppPage.VideoPlayer, mediaWrapper);
    }

    private void ToParentFolder()
    {
        if (SelectedDriveFolder is null || ParentItem is null)
        {
            return;
        }

        Interlocked.Increment(ref _explorerRequestVersion);
        string id = ParentItem.ParentItemId;
        List<CachedDriveItem>? parentItemList = _cacheHelper.GetDriveOrItemsWithParentId(SelectedDriveFolder, id);

        SelectedDriveId = SelectedDriveFolder.DriveId;
        ExplorerItemsList = parentItemList;
        _mediaSessionState.SetCurrentFolderItems(parentItemList);

        if (_cacheHelper.IsParentChildOfDrive(SelectedDriveFolder, id))
        {
            ParentItem = null;
        }
        else
        {
            ParentItem = _cacheHelper.GetParentItemByParentItemId(SelectedDriveFolder, ParentItem.ParentItemId);
        }
    }

    private void ToSettingsPage()
    {
        _navigationService.Navigate(AppPage.Settings);
    }
}
