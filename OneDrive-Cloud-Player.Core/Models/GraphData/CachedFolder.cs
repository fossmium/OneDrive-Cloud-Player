using System.Text.Json.Serialization;

namespace OneDrive_Cloud_Player.Core.Models.GraphData;

/// <summary>
/// Represents a single cached folder listing and when it was last fetched from Microsoft Graph.
/// </summary>
public sealed class CachedFolder
{
    private string _folderId = string.Empty;
    private List<CachedDriveItem> _items = new();

    [JsonPropertyName("folderId")]
    public string FolderId
    {
        get => _folderId;
        set => _folderId = value ?? string.Empty;
    }

    [JsonPropertyName("cachedAtUtc")]
    public DateTimeOffset CachedAtUtc { get; set; }

    [JsonPropertyName("items")]
    public List<CachedDriveItem> Items
    {
        get => _items;
        set => _items = value ?? new List<CachedDriveItem>();
    }

    internal CachedFolder Clone()
    {
        return new CachedFolder
        {
            FolderId = FolderId,
            CachedAtUtc = CachedAtUtc,
            Items = Items.Select(item => item.Clone()).ToList()
        };
    }
}
