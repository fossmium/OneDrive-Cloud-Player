using Newtonsoft.Json;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents the cached OneDrive structure for a single signed-in user.
/// </summary>
public class OneDriveCache
{
    public OneDriveCache(string userId)
    {
        Drives = new List<CachedDrive>();
        UserId = userId;
    }

    [JsonProperty("userId")]
    public string UserId { get; set; }

    [JsonProperty("drives")]
    public List<CachedDrive> Drives { get; set; }
}
