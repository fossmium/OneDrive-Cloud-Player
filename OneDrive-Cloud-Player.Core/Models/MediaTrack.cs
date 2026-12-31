namespace OneDrive_Cloud_Player.Core.Models;

/// <summary>
/// Platform-agnostic descriptor for an embedded subtitle or audio track.
/// </summary>
public readonly struct MediaTrack : IEquatable<MediaTrack>
{
    public int Id { get; }
    public string Name { get; }

    public MediaTrack(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public bool Equals(MediaTrack other)
        => Id == other.Id && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj)
        => obj is MediaTrack other && Equals(other);

    public override int GetHashCode()
        => HashCode.Combine(Id, Name);

    public static bool operator ==(MediaTrack left, MediaTrack right) => left.Equals(right);
    public static bool operator !=(MediaTrack left, MediaTrack right) => !left.Equals(right);

    public override string ToString() => Name ?? string.Empty;
}
