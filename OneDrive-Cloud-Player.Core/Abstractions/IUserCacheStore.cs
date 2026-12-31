using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Abstractions;

/// <summary>
/// Persists per-user OneDrive metadata caches.
/// </summary>
public interface IUserCacheStore
{
    Task<UserDriveCache?> LoadAsync(string userId, CancellationToken cancellationToken = default);
    Task ReadModifyWriteAsync(string userId, Func<UserDriveCache?, UserDriveCache?> transform, CancellationToken cancellationToken = default);
    Task DeleteAsync(string userId, CancellationToken cancellationToken = default);
}
