namespace OneDrive_Cloud_Player.Core.Abstractions;

public enum AppPage
{
    Login,
    Main,
    Settings,
    VideoPlayer
}

public interface INavigationService
{
    bool CanGoBack { get; }
    bool GoBack();
    bool Navigate(AppPage page, object? parameter = null);
}
