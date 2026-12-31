using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Abstractions;

/// <summary>
/// Holds the current folder's filtered list of playable media files for next/previous navigation.
/// </summary>
public interface IMediaSessionState
{
    IReadOnlyList<CachedDriveItem> PlayableMediaItems { get; }
    void SetCurrentFolderItems(IEnumerable<CachedDriveItem>? items);
}
