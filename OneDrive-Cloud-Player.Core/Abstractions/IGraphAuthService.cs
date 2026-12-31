namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IGraphAuthService
{
    Task InitializeAsync();
    Task<bool> IsLoggedInAsync();
    Task<string?> GetAccessTokenAsync();
    Task<string?> AcquireTokenInteractiveAsync();
    Task<string?> GetCurrentUserIdAsync();
    Task SignOutAsync();
}
