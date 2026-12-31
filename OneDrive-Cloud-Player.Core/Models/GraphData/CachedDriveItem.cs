using Newtonsoft.Json;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents a cached drive item (folder or playable media file).
/// </summary>
public class CachedDriveItem
{
    [JsonProperty("itemId")]
    public string ItemId { get; set; } = string.Empty;

    [JsonProperty("parentItemId")]
    public string ParentItemId { get; set; } = string.Empty;

    [JsonProperty("isFolder")]
    public bool IsFolder { get; set; }

    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;

    [JsonProperty("size")]
    public long? Size { get; set; }

    [JsonProperty("childCount")]
    public int? ChildCount { get; set; }

    [JsonProperty("mimeType")]
    public string? MimeType { get; set; }
}
