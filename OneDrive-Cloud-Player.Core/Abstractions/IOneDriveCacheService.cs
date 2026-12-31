using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Abstractions;

public sealed class DrivesRefreshedEventArgs(string userId, IReadOnlyList<CachedDrive> drives) : EventArgs
{
    public string UserId { get; } = userId;
    public IReadOnlyList<CachedDrive> Drives { get; } = drives;
}

public sealed class FolderRefreshedEventArgs(
    string userId,
    DriveKey driveKey,
    string folderItemId,
    IReadOnlyList<CachedDriveItem> items) : EventArgs
{
    public string UserId { get; } = userId;
    public DriveKey DriveKey { get; } = driveKey;
    public string FolderItemId { get; } = folderItemId;
    public IReadOnlyList<CachedDriveItem> Items { get; } = items;
}

/// <summary>
/// Manages per-user OneDrive drive and folder metadata caching with stale-while-revalidate refresh.
/// </summary>
public interface IOneDriveCacheService : IDisposable
{
    event EventHandler<DrivesRefreshedEventArgs>? DrivesRefreshed;
    event EventHandler<FolderRefreshedEventArgs>? FolderRefreshed;
    event EventHandler? CacheCleared;

    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CachedDrive>> GetDrivesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CachedDrive>> RefreshDrivesAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CachedDriveItem>?> GetFolderItemsAsync(
        CachedDrive drive,
        string folderItemId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CachedDriveItem>?> RefreshFolderItemsAsync(
        CachedDrive drive,
        string folderItemId,
        CancellationToken cancellationToken = default);

    Task ClearCurrentUserCacheAsync(CancellationToken cancellationToken = default);
    Task FlushAsync(CancellationToken cancellationToken = default);
    void ResetSession();
}
