using System.Text.Json.Serialization;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents a cached drive (either the user's personal OneDrive or a shared folder).
/// </summary>
public class CachedDrive
{
    private string _driveId = string.Empty;
    private string _id = string.Empty;
    private string _driveName = string.Empty;
    private List<CachedDriveItem> _itemList = new();

    [JsonPropertyName("driveId")]
    public string DriveId
    {
        get => _driveId;
        set => _driveId = value ?? string.Empty;
    }

    [JsonPropertyName("id")]
    public string Id
    {
        get => _id;
        set => _id = value ?? string.Empty;
    }

    [JsonPropertyName("driveName")]
    public string DriveName
    {
        get => _driveName;
        set => _driveName = value ?? string.Empty;
    }

    [JsonPropertyName("ownerName")]
    public string? OwnerName { get; set; }

    [JsonPropertyName("isSharedFolder")]
    public bool IsSharedFolder { get; set; }

    [JsonPropertyName("childrenCount")]
    public int? ChildrenCount { get; set; }

    [JsonPropertyName("items")]
    public List<CachedDriveItem> ItemList
    {
        get => _itemList;
        set => _itemList = value ?? new List<CachedDriveItem>();
    }
}
