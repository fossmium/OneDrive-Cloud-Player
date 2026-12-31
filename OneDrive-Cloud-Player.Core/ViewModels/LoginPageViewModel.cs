using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class LoginPageViewModel : ObservableObject
{
    private readonly IGraphAuthService _authService;
    private readonly IOneDriveCacheService _cacheService;
    private readonly INavigationService _navigationService;

    private bool _isLoginButtonEnabled = true;

    public bool IsLoginButtonEnabled
    {
        get => _isLoginButtonEnabled;
        set
        {
            if (SetProperty(ref _isLoginButtonEnabled, value))
            {
                LoginCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public IAsyncRelayCommand LoginCommand { get; }

    public LoginPageViewModel(
        IGraphAuthService authService,
        IOneDriveCacheService cacheService,
        INavigationService navigationService)
    {
        _authService = authService;
        _cacheService = cacheService;
        _navigationService = navigationService;

        LoginCommand = new AsyncRelayCommand(LoginAsync, () => IsLoginButtonEnabled);
    }

    private async Task LoginAsync()
    {
        IsLoginButtonEnabled = false;
        try
        {
            string? accessToken = await _authService.AcquireTokenInteractiveAsync();
            if (string.IsNullOrEmpty(accessToken))
            {
                return;
            }

            await _cacheService.InitializeAsync();
            _navigationService.Navigate(AppPage.Main);
        }
        finally
        {
            IsLoginButtonEnabled = true;
        }
    }
}
