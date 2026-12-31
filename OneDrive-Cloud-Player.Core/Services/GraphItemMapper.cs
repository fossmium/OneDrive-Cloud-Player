using Microsoft.Graph.Models;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Maps Microsoft Graph <see cref="DriveItem"/> models into cached drive and explorer item models.
/// </summary>
public static class GraphItemMapper
{
    public static CachedDrive MapDrive(DriveItem graphDrive)
    {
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
    public static CachedDriveItem? MapDriveItem(DriveItem graphItem, string parentItemId)
    {
        if (graphItem.Folder is null && graphItem.File is null)
        {
            return null;
        }

        if (graphItem.File is not null)
        {
            string mimeType = graphItem.File.MimeType ?? string.Empty;
            string extension = Path.GetExtension(graphItem.Name ?? string.Empty);
            bool isSupportedMedia = mimeType.Contains("video", StringComparison.OrdinalIgnoreCase)
                                    || mimeType.Contains("audio", StringComparison.OrdinalIgnoreCase)
                                    || extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase);
            if (!isSupportedMedia)
            {
                return null;
            }
        }

        CachedDriveItem convertedItem = new()
        {
            ItemId = graphItem.Id ?? string.Empty,
            ParentItemId = parentItemId,
            IsFolder = graphItem.Folder is not null,
            Name = graphItem.Name ?? string.Empty,
            Size = graphItem.Size ?? 0
        };

        if (convertedItem.IsFolder)
        {
            convertedItem.ChildCount = graphItem.Folder?.ChildCount;
        }
        else
        {
            convertedItem.MimeType = graphItem.File?.MimeType;
        }

        return convertedItem;
    }
}
