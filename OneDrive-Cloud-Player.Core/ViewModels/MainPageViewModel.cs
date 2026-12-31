using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Graph;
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
            User user = await _graph.GetOneDriveUserInformationAsync();
            _dispatcher.Enqueue(() => CurrentUsername = "Hi, " + user.GivenName);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to load user profile info: {ex.Message}");
        }

        try
        {
            await using Stream photoStream = await _graph.GetOneDriveOwnerPhotoAsync();
            using MemoryStream ms = new();
            await photoStream.CopyToAsync(ms);
            byte[] bytes = ms.ToArray();
            _dispatcher.Enqueue(() => ProfileImageBytes = bytes);
        }
        catch (ServiceException)
        {
            // A user may not have a profile photo.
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
                DriveList = _cacheHelper.CurrentUserCache?.Drives.ToList();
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
        await _authService.SignOutAsync();
        _cacheHelper.ResetCache();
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
        ParentItem = null;

        if (SelectedDriveFolder is null)
        {
            return;
        }

        SelectedDriveId = SelectedDriveFolder.DriveId;
        string itemId = SelectedDriveFolder.Id;

        List<CachedDriveItem>? driveItems = await _cacheHelper.GetCachedChildrenFromDriveAsync(SelectedDriveId, itemId);
        if (driveItems is null)
        {
            return;
        }

        Debug.WriteLine(" + Loaded children from selected Drive.");
        ExplorerItemsList = driveItems;
        _mediaSessionState.SetCurrentFolderItems(driveItems);
    }

    public async Task GetChildrenFromItemAsync()
    {
        if (SelectedExplorerItem is null || SelectedDriveFolder is null)
        {
            return;
        }

        if (SelectedExplorerItem.IsFolder)
        {
            CachedDriveItem folderItem = SelectedExplorerItem;
            List<CachedDriveItem>? driveItems = await _cacheHelper.GetCachedChildrenFromItemAsync(SelectedDriveFolder, folderItem.ItemId);
            if (driveItems is null)
            {
                return;
            }

            ParentItem = folderItem;
            Debug.WriteLine(" + Loaded folder.");

            ExplorerItemsList = driveItems;
            _mediaSessionState.SetCurrentFolderItems(driveItems);
        }
        else
        {
            OpenItemWithVideoPlayer(SelectedExplorerItem);
        }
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

    private void ToParentFolder()
    {
        if (SelectedDriveFolder is null || ParentItem is null)
        {
            return;
        }

        string id = ParentItem.ParentItemId;
        List<CachedDriveItem>? parentItemList = _cacheHelper.GetDriveOrItemsWithParentId(SelectedDriveFolder, id);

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
