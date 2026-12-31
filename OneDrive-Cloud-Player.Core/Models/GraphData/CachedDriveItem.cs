using System.Text.Json.Serialization;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents a cached drive item (folder or playable media file).
/// </summary>
public class CachedDriveItem
{
    private string _itemId = string.Empty;
    private string _parentItemId = string.Empty;
    private string _name = string.Empty;

    [JsonPropertyName("itemId")]
    public string ItemId
    {
        get => _itemId;
        set => _itemId = value ?? string.Empty;
    }

    [JsonPropertyName("parentItemId")]
    public string ParentItemId
    {
        get => _parentItemId;
        set => _parentItemId = value ?? string.Empty;
    }

    [JsonPropertyName("isFolder")]
    public bool IsFolder { get; set; }

    [JsonPropertyName("name")]
    public string Name
    {
        get => _name;
        set => _name = value ?? string.Empty;
    }

    [JsonPropertyName("size")]
    public long? Size { get; set; }

    [JsonPropertyName("childCount")]
    public int? ChildCount { get; set; }

    [JsonPropertyName("mimeType")]
    public string? MimeType { get; set; }
}
