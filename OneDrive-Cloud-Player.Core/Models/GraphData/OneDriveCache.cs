using System.Text.Json.Serialization;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents the cached OneDrive structure for a single signed-in user.
/// </summary>
public class OneDriveCache
{
    private string _userId = string.Empty;
    private List<CachedDrive> _drives = new();

    public OneDriveCache()
    {
    }

    public OneDriveCache(string userId)
    {
        UserId = userId;
    }

    [JsonPropertyName("userId")]
    public string UserId
    {
        get => _userId;
        set => _userId = value ?? string.Empty;
    }

    [JsonPropertyName("drives")]
    public List<CachedDrive> Drives
    {
        get => _drives;
        set => _drives = value ?? new List<CachedDrive>();
    }
}
