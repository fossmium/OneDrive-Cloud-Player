using Microsoft.Graph.Models;

namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IGraphService
{
    Task<Drive?> GetDriveInformationAsync(string driveId, CancellationToken cancellationToken = default);
    Task<User?> GetOneDriveUserInformationAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriveItem>?> GetChildrenOfItemAsync(string driveId, string itemId, CancellationToken cancellationToken = default);
    Task<DriveItem?> GetUserRootDriveAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DriveItem>> GetSharedDrivesAsync(CancellationToken cancellationToken = default);
    Task<Stream?> GetOneDriveOwnerPhotoAsync(CancellationToken cancellationToken = default);
    Task<DriveItem?> GetItemInformationAsync(string driveId, string itemId, CancellationToken cancellationToken = default);
}
