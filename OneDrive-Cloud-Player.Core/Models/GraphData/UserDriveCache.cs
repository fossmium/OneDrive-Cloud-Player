using System.Text.Json.Serialization;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Root persisted cache document for a single signed-in OneDrive user.
/// </summary>
public sealed class UserDriveCache
{
    public const int CurrentSchemaVersion = 2;

    private string _userId = string.Empty;
    private List<CachedDriveData> _drives = new();

    public UserDriveCache()
    {
    }

    public UserDriveCache(string userId)
    {
        UserId = userId;
    }

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("userId")]
    public string UserId
    {
        get => _userId;
        set => _userId = value ?? string.Empty;
    }

    [JsonPropertyName("drivesCachedAtUtc")]
    public DateTimeOffset? DrivesCachedAtUtc { get; set; }

    [JsonPropertyName("drives")]
    public List<CachedDriveData> Drives
    {
        get => _drives;
        set => _drives = value ?? new List<CachedDriveData>();
    }

    internal UserDriveCache Clone()
    {
        return new UserDriveCache
        {
            SchemaVersion = SchemaVersion,
            UserId = UserId,
            DrivesCachedAtUtc = DrivesCachedAtUtc,
            Drives = Drives.Select(drive => drive.Clone()).ToList()
        };
    }
}
