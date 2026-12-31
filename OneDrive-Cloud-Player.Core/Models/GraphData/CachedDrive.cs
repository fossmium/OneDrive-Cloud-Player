using Newtonsoft.Json;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents a cached drive (either the user's personal OneDrive or a shared folder).
/// </summary>
public class CachedDrive
{
    public CachedDrive()
    {
        ItemList = new List<CachedDriveItem>();
    }

    [JsonProperty("driveId")]
    public string DriveId { get; set; } = string.Empty;

    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("driveName")]
    public string DriveName { get; set; } = string.Empty;

    [JsonProperty("ownerName")]
    public string? OwnerName { get; set; }

    [JsonProperty("isSharedFolder")]
    public bool IsSharedFolder { get; set; }

    [JsonProperty("childrenCount")]
    public int? ChildrenCount { get; set; }

    [JsonProperty("items")]
    public List<CachedDriveItem> ItemList { get; set; }
}
