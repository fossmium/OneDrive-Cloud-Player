using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class SettingsPageViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly IOneDriveCacheService _cacheService;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;

    private bool _showDefaultSubtitles;
    private bool _isClearCacheEnabled = true;
    private string _cacheStatusMessage = string.Empty;

    public IRelayCommand ToMainPageCommand { get; }
    public IAsyncRelayCommand DisplayWhatsNewDialogCommand { get; }
    public IAsyncRelayCommand ClearCacheCommand { get; }

    public string AppVersion { get; }
    public string PackageDisplayName { get; }

    public bool ShowDefaultSubtitles
    {
        get => _showDefaultSubtitles;
        set
        {
            if (SetProperty(ref _showDefaultSubtitles, value))
            {
                _settings.ShowDefaultSubtitles = value;
            }
        }
    }

    public bool IsClearCacheEnabled
    {
        get => _isClearCacheEnabled;
        private set
        {
            if (SetProperty(ref _isClearCacheEnabled, value))
            {
                ClearCacheCommand.NotifyCanExecuteChanged();
                ToMainPageCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string CacheStatusMessage
    {
        get => _cacheStatusMessage;
        private set => SetProperty(ref _cacheStatusMessage, value);
    }

    public SettingsPageViewModel(
        ISettingsService settings,
        IOneDriveCacheService cacheService,
        IAppInfoService appInfo,
        INavigationService navigationService,
        IDialogService dialogService)
    {
        _settings = settings;
        _cacheService = cacheService;
        _navigationService = navigationService;
        _dialogService = dialogService;

        _showDefaultSubtitles = _settings.ShowDefaultSubtitles;
        AppVersion = appInfo.Version;
        PackageDisplayName = appInfo.DisplayName;

        ToMainPageCommand = new RelayCommand(ToMainPage, () => IsClearCacheEnabled);
        DisplayWhatsNewDialogCommand = new AsyncRelayCommand(DisplayWhatsNewDialogAsync);
        ClearCacheCommand = new AsyncRelayCommand(ClearCacheAsync, () => IsClearCacheEnabled);
    }

    public void ToMainPage()
    {
        _navigationService.Navigate(AppPage.Main);
    }

    private async Task ClearCacheAsync()
    {
        IsClearCacheEnabled = false;
        CacheStatusMessage = string.Empty;
        try
        {
            await _cacheService.ClearCurrentUserCacheAsync();
            CacheStatusMessage = "Cache cleared.";
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to clear OneDrive cache: {ex.Message}");
            CacheStatusMessage = "Failed to clear cache.";
        }
        finally
        {
            IsClearCacheEnabled = true;
        }
    }

    private Task DisplayWhatsNewDialogAsync()
    {
        return _dialogService.ShowInfoAsync(
            title: $"What's new in {PackageDisplayName} {AppVersion}",
            content: "* Migrated to WinUI 3 on .NET 10\n* Subtitle and audio track selector\n* Bug fixes and stability improvements\n");
    }
}
