namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Configuration options for <see cref="OneDriveCacheService"/>.
/// </summary>
public sealed class OneDriveCacheOptions
{
    /// <summary>
    /// Gets or sets the minimum age of a cached drive list or folder listing before a background
    /// stale-while-revalidate refresh is triggered on read.
    /// </summary>
    public TimeSpan StaleAfter { get; set; } = TimeSpan.FromMinutes(1);
}
