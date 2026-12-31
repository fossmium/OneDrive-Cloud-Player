using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Abstractions;

/// <summary>
/// Event data raised when the cached drive list changes after a background refresh.
/// </summary>
/// <param name="userId">The signed-in user identifier.</param>
/// <param name="drives">The refreshed drive snapshot.</param>
public sealed class DrivesRefreshedEventArgs(string userId, IReadOnlyList<CachedDrive> drives) : EventArgs
{
    /// <summary>
    /// Gets the signed-in user identifier.
    /// </summary>
    public string UserId { get; } = userId;

    /// <summary>
    /// Gets the refreshed drive snapshot.
    /// </summary>
    public IReadOnlyList<CachedDrive> Drives { get; } = drives;
}

/// <summary>
/// Event data raised when a cached folder listing changes after a background refresh.
/// </summary>
/// <param name="userId">The signed-in user identifier.</param>
/// <param name="driveKey">The drive containing the refreshed folder.</param>
/// <param name="folderItemId">The refreshed folder item identifier.</param>
/// <param name="items">The refreshed folder items snapshot.</param>
public sealed class FolderRefreshedEventArgs(
    string userId,
    DriveKey driveKey,
    string folderItemId,
    IReadOnlyList<CachedDriveItem> items) : EventArgs
{
    /// <summary>
    /// Gets the signed-in user identifier.
    /// </summary>
    public string UserId { get; } = userId;

    /// <summary>
    /// Gets the drive containing the refreshed folder.
    /// </summary>
    public DriveKey DriveKey { get; } = driveKey;

    /// <summary>
    /// Gets the refreshed folder item identifier.
    /// </summary>
    public string FolderItemId { get; } = folderItemId;

    /// <summary>
    /// Gets the refreshed folder items snapshot.
    /// </summary>
    public IReadOnlyList<CachedDriveItem> Items { get; } = items;
}

/// <summary>
/// Manages per-user OneDrive drive and folder metadata caching with stale-while-revalidate refresh.
/// </summary>
public interface IOneDriveCacheService : IDisposable
{
    /// <summary>
    /// Occurs when a background refresh detects changes to the signed-in user's drive list.
    /// </summary>
    event EventHandler<DrivesRefreshedEventArgs>? DrivesRefreshed;

    /// <summary>
    /// Occurs when a background refresh detects changes to a cached folder's items.
    /// </summary>
    event EventHandler<FolderRefreshedEventArgs>? FolderRefreshed;

    /// <summary>
    /// Occurs after the current user's cache is cleared from memory and disk.
    /// </summary>
    event EventHandler? CacheCleared;

    /// <summary>
    /// Loads the persisted cache for the currently signed-in user.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the cached drive list, refreshing from Microsoft Graph when missing or stale.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The signed-in user's drives and shared folders.</returns>
    Task<IReadOnlyList<CachedDrive>> GetDrivesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Forces a fresh drive list fetch from Microsoft Graph and updates the cache.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The refreshed drive list.</returns>
    Task<IReadOnlyList<CachedDrive>> RefreshDrivesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the cached items for a folder, refreshing from Microsoft Graph when missing or stale.
    /// </summary>
    /// <param name="drive">The drive containing the folder.</param>
    /// <param name="folderItemId">The folder item identifier (or drive root ID).</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The folder's cached items, or <see langword="null"/> if the folder could not be loaded.</returns>
    Task<IReadOnlyList<CachedDriveItem>?> GetFolderItemsAsync(
        CachedDrive drive,
        string folderItemId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Forces a fresh folder listing fetch from Microsoft Graph and updates the cache.
    /// </summary>
    /// <param name="drive">The drive containing the folder.</param>
    /// <param name="folderItemId">The folder item identifier (or drive root ID).</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The refreshed folder items, or <see langword="null"/> if the refresh failed.</returns>
    Task<IReadOnlyList<CachedDriveItem>?> RefreshFolderItemsAsync(
        CachedDrive drive,
        string folderItemId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears the active user's cached drives and folders from memory and disk.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task ClearCurrentUserCacheAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists any pending dirty cache changes to disk.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    Task FlushAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears in-memory session state and cancels in-flight refreshes without deleting persisted cache files.
    /// </summary>
    void ResetSession();
}
