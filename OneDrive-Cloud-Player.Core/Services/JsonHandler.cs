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
        string tempPath = fullPath + ".tmp";

        await _ioLock.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_baseDirectory);
            await File.WriteAllTextAsync(tempPath, jsonToWrite).ConfigureAwait(false);
            File.Move(tempPath, fullPath, overwrite: true);
            Debug.WriteLine($" + Written JSON to {fileName}.");
        }
        finally
        {
            _ioLock.Release();
        }
    }
}
