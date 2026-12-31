namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Uniquely identifies a drive or shared folder root in the cache.
/// </summary>
/// <param name="DriveId">The Microsoft Graph drive identifier.</param>
/// <param name="RootItemId">The root folder item identifier within the drive.</param>
public readonly record struct DriveKey(string DriveId, string RootItemId)
{
    /// <summary>
    /// Creates a <see cref="DriveKey"/> from a cached drive descriptor.
    /// </summary>
    /// <param name="drive">The cached drive.</param>
    /// <returns>The corresponding drive key.</returns>
    public static DriveKey FromDrive(CachedDrive drive)
    {
        ArgumentNullException.ThrowIfNull(drive);
        return new DriveKey(drive.DriveId, drive.Id);
    }
}
