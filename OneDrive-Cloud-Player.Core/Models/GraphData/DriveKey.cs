namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Uniquely identifies a drive or shared folder root in the cache.
/// </summary>
public readonly record struct DriveKey(string DriveId, string RootItemId)
{
    public static DriveKey FromDrive(CachedDrive drive) => new(drive.DriveId, drive.Id);
}
