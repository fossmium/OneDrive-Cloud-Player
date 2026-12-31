using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OneDrive_Cloud_Player.Core.Abstractions;
using OneDrive_Cloud_Player.Core.Models.GraphData;

namespace OneDrive_Cloud_Player.Core.Services;

/// <summary>
/// Persists each user's OneDrive metadata cache as an isolated JSON file under <c>&lt;appData&gt;\cache</c>.
/// </summary>
public sealed class JsonUserCacheStore : IUserCacheStore
{
    private const string CacheSubdirectoryName = "cache";
    private const string LegacyCacheFileName = "graphcache.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _appDataDirectory;
    private readonly JsonHandler _jsonHandler;

    public JsonUserCacheStore(string? baseDirectory = null)
    {
        _appDataDirectory = baseDirectory ?? AppStoragePaths.GetAppDataDirectory();
        string cacheDirectory = Path.Combine(_appDataDirectory, CacheSubdirectoryName);
        _jsonHandler = new JsonHandler(cacheDirectory);
    }

    internal string CacheDirectory => Path.Combine(_appDataDirectory, CacheSubdirectoryName);

    public async Task<UserDriveCache?> LoadAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return null;
        }

        string fileName = GetCacheFileName(userId);
        string? json = await _jsonHandler.ReadJsonAsync(fileName, cancellationToken).ConfigureAwait(false);
        return TryDeserialize(json, userId);
    }

    public Task ReadModifyWriteAsync(
        string userId,
        Func<UserDriveCache?, UserDriveCache?> transform,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Task.CompletedTask;
        }

        string fileName = GetCacheFileName(userId);
        return _jsonHandler.ReadModifyWriteJsonAsync(
            fileName,
            existingJson =>
            {
                UserDriveCache? diskCache = TryDeserialize(existingJson, userId);
                UserDriveCache? updated = transform(diskCache);
                if (updated is null)
                {
                    return null;
                }

                updated.SchemaVersion = UserDriveCache.CurrentSchemaVersion;
                updated.UserId = userId;
                return JsonSerializer.Serialize(updated, SerializerOptions);
            },
            cancellationToken);
    }

    public async Task DeleteAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(userId))
        {
            string fileName = GetCacheFileName(userId);
            await _jsonHandler.DeleteFileAsync(fileName, cancellationToken).ConfigureAwait(false);
        }

        TryDeleteLegacyCacheFiles();
    }

    internal static string GetCacheFileName(string userId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(userId));
        string hexPrefix = Convert.ToHexString(hash)[..32].ToLowerInvariant();
        return $"user-{hexPrefix}.json";
    }

    private static UserDriveCache? TryDeserialize(string? json, string expectedUserId)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            UserDriveCache? cache = JsonSerializer.Deserialize<UserDriveCache>(json, SerializerOptions);
            if (cache is null)
                return null;

            if (cache.SchemaVersion != UserDriveCache.CurrentSchemaVersion)
                return null;

            if (!string.Equals(cache.UserId, expectedUserId, StringComparison.Ordinal))
                return null;

            return cache;
        }
        catch (JsonException ex)
        {
            Debug.WriteLine($"Failed to deserialize user cache file: {ex.Message}");
            return null;
        }
    }

    private void TryDeleteLegacyCacheFiles()
    {
        TryDeleteFile(Path.Combine(_appDataDirectory, LegacyCacheFileName));
        TryDeleteFile(Path.Combine(_appDataDirectory, LegacyCacheFileName + ".lock"));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of legacy cache artifacts.
        }
    }
}
