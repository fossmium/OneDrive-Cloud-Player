using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class SettingsPageViewModel : ObservableObject
{
    private readonly ISettingsService _settings;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;

    private bool _showDefaultSubtitles;

    public IRelayCommand ToMainPageCommand { get; }
    public IAsyncRelayCommand DisplayWhatsNewDialogCommand { get; }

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

    public SettingsPageViewModel(
        ISettingsService settings,
        IAppInfoService appInfo,
        INavigationService navigationService,
        IDialogService dialogService)
    {
        _settings = settings;
        _navigationService = navigationService;
        _dialogService = dialogService;

        _showDefaultSubtitles = _settings.ShowDefaultSubtitles;
        AppVersion = appInfo.Version;
        PackageDisplayName = appInfo.DisplayName;

        ToMainPageCommand = new RelayCommand(ToMainPage);
        DisplayWhatsNewDialogCommand = new AsyncRelayCommand(DisplayWhatsNewDialogAsync);
    }

    public void ToMainPage()
    {
        _navigationService.Navigate(AppPage.Main);
    }

    private Task DisplayWhatsNewDialogAsync()
    {
        return _dialogService.ShowInfoAsync(
            title: $"What's new in {PackageDisplayName} {AppVersion}",
            content: "* Migrated to WinUI 3 on .NET 10\n* Subtitle and audio track selector\n* Bug fixes and stability improvements\n");
    }
}
