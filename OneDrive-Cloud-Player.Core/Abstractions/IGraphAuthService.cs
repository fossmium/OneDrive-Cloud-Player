namespace OneDrive_Cloud_Player.Core.Abstractions;

/// <summary>
/// Pairs an acquired Graph access token with the user ID and authentication session that produced it.
/// </summary>
public sealed record AuthTokenResult(string AccessToken, string? UserId, long SessionId);

public interface IGraphAuthService
{
    long CurrentSessionId { get; }
    Task InitializeAsync();
    Task<bool> IsLoggedInAsync();
    Task<string?> GetAccessTokenAsync();
    Task<AuthTokenResult?> GetAccessTokenWithSessionAsync();
    Task<string?> AcquireTokenInteractiveAsync();
    Task<string?> GetCurrentUserIdAsync();
    Task SignOutAsync();
}
