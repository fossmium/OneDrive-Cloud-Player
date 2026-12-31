using System.Diagnostics;

namespace OneDrive_Cloud_Player.Core.Services;

public class JsonHandler
{
    private readonly string _baseDirectory;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public JsonHandler(string? baseDirectory = null)
    {
        _baseDirectory = baseDirectory ?? AppStoragePaths.GetAppDataDirectory();
        Directory.CreateDirectory(_baseDirectory);
    }

    public async Task<string?> ReadJsonAsync(string fileName)
    {
        string fullPath = Path.Combine(_baseDirectory, fileName);
        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!File.Exists(fullPath))
            {
                return null;
            }

            string content = await File.ReadAllTextAsync(fullPath).ConfigureAwait(false);
            Debug.WriteLine($" + Retrieved JSON from {fileName}.");
            return content;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task WriteJsonAsync(string jsonToWrite, string fileName)
    {
        string fullPath = Path.Combine(_baseDirectory, fileName);
        string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            await File.WriteAllTextAsync(tempPath, jsonToWrite).ConfigureAwait(false);
            const int maxReplaceAttempts = 5;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tempPath, fullPath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (attempt < maxReplaceAttempts && (ex is IOException or UnauthorizedAccessException))
                {
                    await Task.Delay(10 * attempt).ConfigureAwait(false);
                }
            }

            Debug.WriteLine($" + Written JSON to {fileName}.");
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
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
            // Best-effort cleanup of orphaned temp files.
        }
    }
}
