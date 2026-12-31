using Microsoft.Graph;

namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IGraphService
{
    Task<Drive> GetDriveInformationAsync(string driveId);
    Task<User> GetOneDriveUserInformationAsync();
    Task<IDriveItemChildrenCollectionPage?> GetChildrenOfItemAsync(string driveId, string itemId);
    Task<DriveItem> GetUserRootDriveAsync();
    Task<IDriveSharedWithMeCollectionPage> GetSharedDrivesAsync();
    Task<Stream> GetOneDriveOwnerPhotoAsync();
    Task<DriveItem> GetItemInformationAsync(string driveId, string itemId);
}
