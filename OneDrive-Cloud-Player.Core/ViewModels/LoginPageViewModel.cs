using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Services;

namespace OneDrive_Cloud_Player.Core.ViewModels;

public class LoginPageViewModel : ObservableObject
{
    private readonly IGraphAuthService _authService;
    private readonly CacheHelper _cacheHelper;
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
        CacheHelper cacheHelper,
        INavigationService navigationService)
    {
        _authService = authService;
        _cacheHelper = cacheHelper;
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

            bool hasAlreadyLoggedIn = _cacheHelper.Cache.Count != 0;
            await _cacheHelper.InitializeAsync(hasAlreadyLoggedIn);
            _navigationService.Navigate(AppPage.Main);
        }
        finally
        {
            IsLoginButtonEnabled = true;
        }
    }
}
