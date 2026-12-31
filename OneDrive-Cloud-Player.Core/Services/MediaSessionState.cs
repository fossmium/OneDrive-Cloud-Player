using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

public class MediaSessionState : IMediaSessionState
{
    private List<CachedDriveItem> _playableMediaItems = new();

    public IReadOnlyList<CachedDriveItem> PlayableMediaItems => _playableMediaItems;

    public void SetCurrentFolderItems(IEnumerable<CachedDriveItem>? items)
    {
        if (items is null)
        {
            _playableMediaItems = new List<CachedDriveItem>();
            return;
        }

        _playableMediaItems = items.Where(item => !item.IsFolder).ToList();
    }
}
