using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Models;

/// <summary>
/// Pairs a <see cref="CachedDriveItem"/> with the ID of the drive that owns it.
/// </summary>
public class MediaWrapper
{
    public CachedDriveItem CachedDriveItem { get; set; }
    public string DriveId { get; }

    public MediaWrapper(CachedDriveItem cachedDriveItem, string driveId)
    {
        DriveId = driveId;
        CachedDriveItem = cachedDriveItem;
    }
}
