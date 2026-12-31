using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Abstractions;

/// <summary>
/// Persists per-user OneDrive metadata caches.
/// </summary>
public interface IUserCacheStore
{
    /// <summary>
    /// Loads the persisted cache for the specified user, or returns <see langword="null"/> if none exists or it is unreadable.
    /// </summary>
    /// <param name="userId">The signed-in user identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The loaded user cache, or <see langword="null"/>.</returns>
    Task<UserDriveCache?> LoadAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically reads, transforms, and persists the user's cache file.
    /// </summary>
    /// <param name="userId">The signed-in user identifier.</param>
    /// <param name="transform">A transform returning the updated cache, or <see langword="null"/> to skip writing.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task ReadModifyWriteAsync(string userId, Func<UserDriveCache?, UserDriveCache?> transform, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the persisted cache for the specified user.
    /// </summary>
    /// <param name="userId">The signed-in user identifier.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task DeleteAsync(string userId, CancellationToken cancellationToken = default);
}
