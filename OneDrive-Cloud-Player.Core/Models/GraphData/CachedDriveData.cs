using System.Text.Json.Serialization;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Pairs a <see cref="CachedDrive"/> with its per-folder cached item listings keyed by folder ID.
/// </summary>
public sealed class CachedDriveData
{
    private CachedDrive _drive = new();
    private Dictionary<string, CachedFolder> _folders = new(StringComparer.Ordinal);

    [JsonPropertyName("drive")]
    public CachedDrive Drive
    {
        get => _drive;
        set => _drive = value ?? new CachedDrive();
    }

    [JsonPropertyName("folders")]
    public Dictionary<string, CachedFolder> Folders
    {
        get => _folders;
        set => _folders = value is null
            ? new Dictionary<string, CachedFolder>(StringComparer.Ordinal)
            : new Dictionary<string, CachedFolder>(value, StringComparer.Ordinal);
    }

    internal CachedDriveData Clone()
    {
        Dictionary<string, CachedFolder> clonedFolders = new(_folders.Count, StringComparer.Ordinal);
        foreach ((string folderId, CachedFolder folder) in _folders)
        {
            clonedFolders[folderId] = folder.Clone();
        }

        return new CachedDriveData
        {
            Drive = Drive.Clone(),
            Folders = clonedFolders
        };
    }
}
