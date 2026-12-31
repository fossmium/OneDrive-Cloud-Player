using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Maps Microsoft Graph <see cref="DriveItem"/> models into cached drive and explorer item models.
/// </summary>
public static class GraphItemMapper
{
    /// <summary>
    /// Converts a Microsoft Graph drive root or shared folder item into a <see cref="CachedDrive"/>.
    /// </summary>
    /// <param name="graphDrive">The Graph drive item to map.</param>
    /// <returns>The mapped drive descriptor.</returns>
    public static CachedDrive MapDrive(DriveItem graphDrive)
    {
        ArgumentNullException.ThrowIfNull(graphDrive);

        CachedDrive drive = new()
        {
            Id = graphDrive.Id ?? string.Empty,
            ChildrenCount = graphDrive.Folder?.ChildCount
        };

        if (graphDrive.RemoteItem is null)
        {
            drive.DriveName = "Your Drive";
            drive.DriveId = graphDrive.ParentReference?.DriveId ?? string.Empty;
            drive.IsSharedFolder = false;
        }
        else
        {
            drive.DriveName = graphDrive.Name ?? string.Empty;
            drive.DriveId = graphDrive.RemoteItem.ParentReference?.DriveId ?? string.Empty;
            drive.IsSharedFolder = true;
        }

        return drive;
    }

    /// <summary>
    /// Converts a Graph <see cref="DriveItem"/> to a <see cref="CachedDriveItem"/>,
    /// keeping only folders and playable audio/video files (including .mkv workaround).
    /// </summary>
    /// <param name="graphItem">The Graph item to convert.</param>
    /// <param name="parentItemId">The parent folder identifier.</param>
    /// <returns>The mapped item, or <see langword="null"/> if the item is not a folder or supported media file.</returns>
    public static CachedDriveItem? MapDriveItem(DriveItem graphItem, string parentItemId)
    {
        ArgumentNullException.ThrowIfNull(graphItem);

        bool isFolder = graphItem.Folder is not null;
        bool isFile = graphItem.File is not null;

        if (!isFolder && !isFile)
            return null;

        if (isFile && !IsSupportedMediaFile(graphItem))
            return null;

        CachedDriveItem convertedItem = new()
        {
            ItemId = graphItem.Id ?? string.Empty,
            ParentItemId = parentItemId,
            IsFolder = isFolder,
            Name = graphItem.Name ?? string.Empty,
            Size = graphItem.Size ?? 0
        };

        if (isFolder)
        {
            convertedItem.ChildCount = graphItem.Folder?.ChildCount;
        }
        else
        {
            convertedItem.MimeType = graphItem.File?.MimeType;
        }

        return convertedItem;
    }

    private static bool IsSupportedMediaFile(DriveItem graphItem)
    {
        string mimeType = graphItem.File?.MimeType ?? string.Empty;
        if (mimeType.Contains("video", StringComparison.OrdinalIgnoreCase))
            return true;

        if (mimeType.Contains("audio", StringComparison.OrdinalIgnoreCase))
            return true;

        string extension = Path.GetExtension(graphItem.Name ?? string.Empty);
        return extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase);
    }
}
